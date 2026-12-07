"""Opt-in SimSwap-only execution experiments. GPEN policy stays independent."""
import os
import threading
import torch

MODES = ('legacy', 'fp32_graph', 'fp16_safe', 'bf16_safe', 'fp16_graph', 'bf16_graph')
GRAPH_MODES = ('fp32_graph', 'fp16_graph', 'bf16_graph')
MIXED_MODES = ('fp16_safe', 'bf16_safe', 'fp16_graph', 'bf16_graph')


def bf16_upsample_input(module, args):
    # CUDA 11.8 / PyTorch 2.0.1 lacks BF16 bilinear interpolation.
    # Leave only that operation in FP32; downstream conv autocast is unchanged.
    if args and args[0].dtype == torch.bfloat16:
        return (args[0].float(),) + args[1:]
    return None


def requested_mode():
    mode = os.environ.get('DOT_FLUXCORE_MODE', 'legacy').strip().lower()
    if mode not in MODES:
        raise ValueError('DOT_FLUXCORE_MODE must be one of ' + ', '.join(MODES))
    return mode


class SimSwapCore:
    def __init__(self, model, mode):
        if mode not in MODES[1:]:
            raise ValueError('Expected an experimental FLUXCORE mode')
        self.model = model
        self.mode = mode
        self.status = 'pending'
        self.calls = self.replays = self.mixed_calls = self.fallbacks = 0
        self.reason = None
        self.graph = None
        self.owner = None
        self.signature = None
        self.startup_max_error = None
        self.startup_vs_fp32_max_error = None
        self.startup_vs_fp32_mean_error = None
        self.bf16_upsample_hooks = []
        self.mixed_dtype = (torch.float16 if mode.startswith('fp16') else
                            torch.bfloat16 if mode.startswith('bf16') else None)
        self.lock = threading.RLock()
        self.reserve_mib = int(os.environ.get('DOT_FLUX_RESERVE_MIB',
                               '4096' if os.environ.get('DOT_FLUX_PROFILE') == 'coexist' else '2048'))
        if self.reserve_mib < 0:
            raise ValueError('DOT_FLUX_RESERVE_MIB must be nonnegative')
        if mode in MIXED_MODES:
            # The generator's custom normalization/style math is protected by
            # opt-in flags; checkpoint weights and ArcFace are not converted.
            for module in model.netG.modules():
                if type(module).__name__ in ('InstanceNorm', 'ApplyStyle'):
                    module.fluxcore_fp32 = True
                if self.mixed_dtype == torch.bfloat16 and isinstance(module, torch.nn.Upsample) and module.mode == 'bilinear':
                    self.bf16_upsample_hooks.append(module.register_forward_pre_hook(bf16_upsample_input))

    def _forward(self, att, identity):
        return self.model(None, att, identity, None, True)[0]

    def _candidate_forward(self, att, identity):
        if self.mixed_dtype is None:
            return self._forward(att, identity)
        # No cached autocast weights spanning capture/warm-up contexts.
        with torch.autocast('cuda', dtype=self.mixed_dtype, cache_enabled=False):
            return self._forward(att, identity).float()

    def _mixed_quality_gate(self, candidate, reference):
        diff = (candidate.float() - reference.float()).abs()
        maxerr, meanerr = diff.max().item(), diff.mean().item()
        if not (0 <= maxerr <= 4 / 255 and 0 <= meanerr <= 1 / 255):
            raise RuntimeError('Mixed vs FP32 startup parity failed: max={} mean={}'.format(maxerr, meanerr))
        self.startup_vs_fp32_max_error = max(maxerr, self.startup_vs_fp32_max_error or 0)
        self.startup_vs_fp32_mean_error = max(meanerr, self.startup_vs_fp32_mean_error or 0)

    def _disable(self, reason):
        self.graph = None
        self.status = 'fallback'
        self.reason = str(reason)
        print('[FLUXCORE] {} -> eager FP32: {}'.format(self.mode, self.reason))

    @staticmethod
    def _sig(att, identity):
        return tuple((tuple(t.shape), tuple(t.stride()), t.dtype, t.device)
                     for t in (att, identity))

    def _prepare(self, att, identity):
        # Capture on the calling thread, after ordinary model initialization.
        # No profiling synchronization is added to steady-state replay.
        if torch.cuda.mem_get_info(att.device)[0] < self.reserve_mib * 2**20:
            raise RuntimeError('Insufficient free VRAM before capture')
        current = torch.cuda.current_stream(att.device)
        static_att = att.clone(memory_format=torch.preserve_format)
        static_id = identity.clone(memory_format=torch.preserve_format)
        warm = torch.cuda.Stream(device=att.device)
        warm.wait_stream(current)
        with torch.cuda.stream(warm):
            for _ in range(3):
                ref = self._candidate_forward(static_att, static_id)
            ref = ref.clone()
        current.wait_stream(warm)
        if self.mixed_dtype is not None:
            self._mixed_quality_gate(ref, self._forward(static_att, static_id))
        graph = torch.cuda.CUDAGraph()
        with torch.cuda.graph(graph, stream=warm):
            output = self._candidate_forward(static_att, static_id)
        graph.replay()
        err = (output - ref).abs().max().item()
        if not (0 <= err <= 1 / 255):
            raise RuntimeError('Graph startup parity failed: {}'.format(err))
        # Second input checks that replay really consumes new target pixels.
        alternate = att.flip(-1)
        expected = self._candidate_forward(alternate, identity)
        if self.mixed_dtype is not None:
            self._mixed_quality_gate(expected, self._forward(alternate, identity))
        static_att.copy_(alternate)
        graph.replay()
        err2 = (output - expected).abs().max().item()
        if not (0 <= err2 <= 1 / 255):
            raise RuntimeError('Graph changed-input parity failed: {}'.format(err2))
        self.startup_max_error = max(err, err2)
        if torch.cuda.mem_get_info(att.device)[0] < self.reserve_mib * 2**20:
            raise RuntimeError('Graph exceeds configured VRAM headroom')
        self.graph = graph, static_att, static_id, output
        self.signature = self._sig(att, identity)
        self.owner = (threading.get_ident(), current.cuda_stream)
        self.status = 'active'
        print('[FLUXCORE] SimSwap {} graph ready; startup max error {:.6g}'.format(self.mode.split('_')[0].upper(), self.startup_max_error))

    @torch.inference_mode()
    def __call__(self, att, identity):
        with self.lock:
            self.calls += 1
            if self.status == 'fallback':
                self.fallbacks += 1
                return self._forward(att, identity)
            if not att.is_cuda or not identity.is_cuda or att.device != identity.device:
                self._disable('CUDA tensors on one device required')
                self.fallbacks += 1
                return self._forward(att, identity)
            if self.status == 'pending' and self.mixed_dtype == torch.bfloat16 and not torch.cuda.is_bf16_supported():
                self._disable('BF16 unsupported')
                self.fallbacks += 1
                return self._forward(att, identity)
            if self.mode not in GRAPH_MODES:
                try:
                    # Preserve the patch-01 eager FP16 autocast policy as a control.
                    with torch.autocast('cuda', dtype=self.mixed_dtype):
                        out = self._forward(att, identity)
                    self.mixed_calls += 1
                    # Retain legacy numerical safety; this is a host sync.
                    if bool(torch.isfinite(out).all()):
                        if self.status != 'active':
                            if self.mode == 'bf16_safe':
                                self._mixed_quality_gate(out, self._forward(att, identity))
                            print('[FLUXCORE] SimSwap {} active; GPEN remains FP32'.format(self.mode))
                        self.status = 'active'
                        return out.float()
                    self._disable('Nonfinite mixed-precision output')
                except (RuntimeError, NotImplementedError) as exc:
                    self._disable(exc)
                self.fallbacks += 1
                return self._forward(att, identity)
            if self.graph is None:
                try:
                    self._prepare(att, identity)
                except (RuntimeError, NotImplementedError) as exc:
                    self._disable(exc)
                    self.fallbacks += 1
                    return self._forward(att, identity)
            stream = torch.cuda.current_stream(att.device)
            if self.owner != (threading.get_ident(), stream.cuda_stream) or self.signature != self._sig(att, identity):
                # Do not share static buffers across threads/streams/shapes.
                self.fallbacks += 1
                return self._forward(att, identity)
            graph, static_att, static_id, output = self.graph
            try:
                static_att.copy_(att)
                static_id.copy_(identity)
                graph.replay()
                self.replays += 1
                if self.mixed_dtype is not None:
                    # This sync is intentional until a validated check can be
                    # fused into the existing downstream CPU handoff.
                    if not bool(torch.isfinite(output).all()):
                        self._disable('Nonfinite mixed graph output')
                        self.fallbacks += 1
                        return self._forward(att, identity)
                    self.mixed_calls += 1
                # The compositor may retain several faces. Never expose a
                # graph-owned output that the next replay can overwrite.
                return output.clone()
            except RuntimeError as exc:
                # Exceptional path only. If the context is poisoned, surface
                # the synchronization error instead of hiding it.
                stream.synchronize()
                self._disable(exc)
                self.fallbacks += 1
                return self._forward(att, identity)

    def report(self):
        return dict(mode=self.mode, status=self.status, reason=self.reason,
                    calls=self.calls, graph_replays=self.replays,
                    mixed_calls=self.mixed_calls, fallback_calls=self.fallbacks,
                    startup_max_error=self.startup_max_error,
                    startup_vs_fp32_max_error=self.startup_vs_fp32_max_error,
                    startup_vs_fp32_mean_error=self.startup_vs_fp32_mean_error,
                    bf16_upsample_hooks=len(self.bf16_upsample_hooks),
                    mixed_graph_finite_sync=self.mode in GRAPH_MODES and self.mixed_dtype is not None,
                    reserve_mib=self.reserve_mib)
