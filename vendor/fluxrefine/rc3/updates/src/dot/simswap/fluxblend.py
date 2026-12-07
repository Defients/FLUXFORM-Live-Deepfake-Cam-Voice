"""Experimental lower-face boundary color harmonization; no raw texture transfer."""
import os
from functools import lru_cache
import torch

MODE = os.environ.get('DOT_FLUXBLEND_MODE', 'off').lower()
if MODE not in ('off', 'boundary'):
    raise ValueError('Invalid DOT_FLUXBLEND_MODE')

@lru_cache(maxsize=8)
def zones(h,w,device,dtype):
    y = torch.linspace(0.,1.,h,device=device,dtype=dtype)[:,None]
    x = torch.linspace(0.,1.,w,device=device,dtype=dtype)[None,:]
    r = (((x-.5)/.38).square()+((y-.46)/.42).square()).sqrt()
    def ramp(v):
        v=v.clamp(0.,1.); return v*v*(3.-2.*v)
    # Lower cheek / jaw arc, avoiding central mouth and eyes; broad falloffs.
    lower=ramp((y-.51)/.14)
    ring=ramp((r-.59)/.24)*ramp((1.12-r)/.20)*lower
    left=ramp((.54-x)/.15); right=ramp((x-.46)/.15)
    return torch.stack((ring*left,ring*right))

def harmonize(swap, reference, alpha):
    """CHW float RGB; alpha 2D. Use only two aggregate color vectors."""
    if MODE=='off' or swap.ndim!=3 or swap.shape[0]!=3 or swap.dtype!=torch.float32:
        return swap
    if reference.shape!=swap.shape or alpha.shape!=swap.shape[-2:]:
        return swap
    h,w=swap.shape[-2:]
    if min(h,w)<16: return swap
    z=zones(h,w,swap.device,swap.dtype)
    # Reject dark, clipped, strongly non-skin-like samples. This is a heuristic,
    # not semantic segmentation; do not change alpha or attempt occlusion recovery.
    def eligible(t):
        hi=t.amax(dim=0); lo=t.amin(dim=0)
        l=.299*t[0]+.587*t[1]+.114*t[2]
        return ((l>.20)&(l<.91)&(hi<.98)&(lo>.07)&((hi-lo)<.55)&(t[0]>=t[2]-.05)).to(t.dtype)
    evidence=z*alpha.clamp(0.,1.)*eligible(reference)*eligible(swap)
    mass=evidence.sum(dim=(1,2))
    diff=reference-swap
    delta=(evidence[:,None]*diff[None]).sum(dim=(2,3))/mass[:,None].clamp_min(1.)
    confidence=(mass/(z.sum(dim=(1,2)).clamp_min(1.)*.20)).clamp(0.,1.)
    delta=(delta*.65).clamp(-18./255.,18./255.)*confidence[:,None]
    correction=(delta[:,:,None,None]*z[:,None]).sum(dim=0).clamp(-18./255.,18./255.)
    return (swap+correction).clamp(0.,1.)
