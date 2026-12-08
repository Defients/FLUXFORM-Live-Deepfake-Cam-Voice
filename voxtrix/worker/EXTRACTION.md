# VOXTRIX neural-worker extraction

`rvc_worker.py` is extracted from the RVC Realtime VST reference at upstream RVC revision `81eed5e8f68b6bed1789f682fe78cdd324495afc` (`RVCRealtimeVST/worker/rvc_worker.py`). The upstream component is MIT licensed; the license is preserved in `RVC_REALTIME_VST_LICENSE.txt`.

Initial adaptation status: reference extraction plus VOXTRIX restricted checkpoint preflight (`model_security.py`). Before production use, the vendored RVC inference loader itself must be changed so model instantiation does not perform unrestricted `torch.load` after preflight. Untrusted model parsing and inference must remain inside the isolated worker process.

## VOXTRIX adaptations beyond upstream (2026-12-01)

1. `infer/rtrvc.py` — checkpoint loading uses `torch.load(..., weights_only=True)`; the GPLv3
   praat-parselmouth "pm" F0 method removed (RMVPE/FCPE are the supported paths); deterministic
   seeding hook added for reproducible NSF excitation noise.
2. `infer/rmvpe.py` — pitch-model loading uses `torch.load(..., weights_only=True)`; the asset
   is a verified pure-tensor state_dict (741 keys).
3. `rvc_worker.py` — fixed-seed support, worker-directory `sys.path` insertion, preflight
   security validation before engine construction.
4. `model_assets.py` — VOXTRIX-authored pinned downloader/cache for user-acquired
   RMVPE; source and add-on payloads intentionally omit `rmvpe.pt`.
5. `rvc_convert.py` — VOXTRIX-authored chunked file-conversion harness with metrics;
   PM F0 choice removed from its CLI.

GPL hygiene: praat-parselmouth must not ship in the production runtime package. The dev
runtime still has it installed for comparison purposes only; packaging must exclude it.
