"""Ocular corrections on small, current-frame restored BGR crop regions."""
from functools import lru_cache
from time import perf_counter

import cv2
import numpy as np
_clip = np.core.umath.clip

from dot.ocular_settings import GROUPS


# Anatomical sides. Contours run from the temporal corner to the nasal corner.
EYES = (
    ("right", (33,246,161,160,159,158,157,173,133),
     (33,7,163,144,145,153,154,155,133), (70,63,105,66,107), 468),
    ("left", (263,466,388,387,386,385,384,398,362),
     (263,249,390,373,374,380,381,382,362), (300,293,334,296,336), 473),
)


def ramp(x, low, high):
    t = min(1.,max(0.,(x-low)/(high-low))) if np.isscalar(x) else _clip((x-low)/(high-low), 0., 1.)
    return t*t*(3.-2.*t)


def bump(x):
    return np.maximum(0., 1.-x*x)**2


@lru_cache(maxsize=64)
def grid(h, w):
    return np.indices((h, w), dtype=np.float32)


@lru_cache(maxsize=64)
def roi_feather(h,w):
    yy,xx = grid(h,w)
    return np.minimum(1.,.5*np.minimum(np.minimum(yy,h-1-yy),np.minimum(xx,w-1-xx)))


class OcularEngine:
    """Persist gains only. Every contour, iris coordinate and mask is fresh."""
    def __init__(self):
        self.balance = None
        self.stable_frames = 0
        self.gains = {}
        self.debug = None

    def reset(self):
        self.gains.clear()
        self.balance = None
        self.stable_frames = 0
        self.debug = None

    def apply(self, image, restored, target, s, camera_crop=None):
        debug = s["debug"]
        start = perf_counter() if debug else 0
        diagnostics = {"eyes": {}, "preview": None} if debug else None
        self.debug = None
        if target is None or restored is None:
            self.reset()
            if debug:
                diagnostics["reason"] = "missing current mesh"
            self.debug = diagnostics
            return image
        p = np.asarray(restored, dtype=np.float32)
        t = np.asarray(target, dtype=np.float32)
        if any(a.ndim != 2 or len(a)<468 or a.shape[1]<2 or not np.isfinite(a).all()
               for a in (p,t)):
            self.reset()
            return image
        right = (p[33]+p[133])*.5
        left = (p[263]+p[362])*.5
        baseline = left[:2]-right[:2]
        span = max(1.,float(np.linalg.norm(baseline)))
        axis = baseline/span
        down = np.array([-axis[1],axis[0]],dtype=np.float32)
        offset = p[4,:2]-(right[:2]+left[:2])*.5
        yaw = abs(float(offset@axis))/span
        depth = abs(float(left[2]-right[2]))/span if p.shape[1]>2 else 0.
        pitch = abs(float(offset@down))/span
        wr,wl = (float(np.linalg.norm(p[i,:2]-p[j,:2])) for i,j in ((33,133),(362,263)))
        ratio = min(wr,wl)/max(1.,max(wr,wl))
        pose = (1-ramp(yaw,.13,.38))*(1-ramp(depth,.20,.56))*ramp(ratio,.52,.80)
        pose *= ramp(pitch,.025,.18)*(1-ramp(pitch,.95,1.30))
        adjustment = None
        if s["symmetry"] > 0 and pose > .96 and yaw < .08 and ratio > .91:
            samples = []
            for _,a,b,brows,_ in EYES:
                a,b,br = p[list(a),:2],p[list(b),:2],p[list(brows),:2]
                width = max(1.,float(np.linalg.norm(a[0]-a[-1])))
                opened = float(np.mean((b[2:7]-a[2:7])@down))/width
                inclin = float((a[-1]-a[0])@down)/width
                height = float(((a[0]+a[-1])*.5-br.mean(axis=0))@down)/width
                samples.append((opened,inclin,height))
            difference = np.subtract(*samples)
            plausible = min(v[0] for v in samples)>.19 and np.all(np.abs(difference)<[.10,.15,.18])
            if plausible:
                if self.balance is None or np.max(abs(self.balance-difference))>.038:
                    self.balance = difference
                    self.stable_frames = 0
                self.balance += .08*(difference-self.balance)
                self.stable_frames = min(48,self.stable_frames+1)
                adjustment = self.balance*s["symmetry"]*ramp(self.stable_frames,18,48)
            else:
                self.stable_frames = 0
                self.balance = None
        else:
            self.stable_frames = 0
            self.balance = None
        out = image
        overlay = image.copy() if debug else None
        shared = s
        for side, top_ids, bottom_ids, brow_ids, iris_idx in EYES:
            s = shared if shared["linked"] else dict(shared, **shared[side])
            if adjustment is not None:
                direction = -1 if side=="right" else 1
                s = dict(s)
                for key,value in zip(("upper_open","outer_tilt","brow_lift"),adjustment):
                    s[key] = max(-1.,min(1.,s[key]+direction*value*2.0))
            top, bottom = p[list(top_ids), :2], p[list(bottom_ids), :2]
            brow = p[list(brow_ids), :2]
            center = (top[0]+top[-1])*.5
            axis = top[0]-top[-1]
            width = float(np.linalg.norm(axis))
            if width < 10:
                self.gains.pop(side, None)
                if debug:
                    diagnostics["eyes"][side] = "too small"
                continue
            axis /= width
            down = np.array([-axis[1], axis[0]], dtype=np.float32)
            if np.dot(down, center-brow.mean(axis=0)) < 0:
                down *= -1
            tt, tb = t[list(top_ids),:2], t[list(bottom_ids),:2]
            opening = min(np.median((bottom[2:7]-top[2:7])@down),
                          np.median((tb[2:7]-tt[2:7])@down))/width
            mismatch = max(np.linalg.norm(top-tt,axis=1).mean(),
                           np.linalg.norm(bottom-tb,axis=1).mean())/width
            gain = float(pose*ramp(opening,.055,.20)*(1.-ramp(mismatch,.10,.27)))
            if gain > .015 and camera_crop is not None:
                gain *= self._source_visibility(camera_crop,tt,tb)
            # Immediate protective attack; ease only the recovery. No coordinate EMA.
            old = self.gains.get(side, 0.)
            self.gains[side] = min(gain, old+.38)
            gain = self.gains[side]*s["strength"]*(1 if s["linked"] else s[side+"_gain"])
            info = dict(opening=round(float(opening),2), gain=round(gain,2),
                        pose=round(float(pose),2), agreement=round(float(mismatch),2))
            if debug:
                diagnostics["eyes"][side] = info
            if gain < .015:
                info["reason"] = "pose" if pose < .04 else ("closed / squint" if opening < .09 else "low agreement / gain")
                continue
            points = np.concatenate((top,bottom,brow))
            pad = max(3, int(np.ceil(.34*width)))
            x,y = np.floor(points.min(axis=0)).astype(int)-pad
            x2,y2 = np.ceil(points.max(axis=0)).astype(int)+pad+1
            h,w = image.shape[:2]
            if min(x,y)<0 or x2>w or y2>h:
                info["reason"] = "crop edge"
                self.gains.pop(side,None)
                continue
            patch = image[y:y2,x:x2]
            origin = np.array([x,y],dtype=np.float32)
            roi = self._render(patch, top-origin, bottom-origin, brow-origin, axis, down,
                               width, t, tt, iris_idx, s, gain, info, overlay is not None)
            if roi is not None:
                if out is image:
                    out = image.copy()
                out[y:y2,x:x2] = roi
            if debug:
                tint = info.pop("tint",None)
                if tint is not None:
                    tile = overlay[y:y2,x:x2]
                    np.copyto(tile,cv2.addWeighted(tile,.60,tint,.40,0),where=np.any(tint,axis=2)[:,:,None])
                cv2.rectangle(overlay,(x,y),(x2-1,y2-1),(80,180,100),1)
                cv2.polylines(overlay,[np.rint(np.vstack((top,bottom[-2:0:-1]))).astype("int32")],
                              True,(0,215,255),1,cv2.LINE_AA)
                if "iris_xy" in info:
                    ix,iy = info["iris_xy"]
                    cv2.circle(overlay,(x+ix,y+iy),2,(250,150,30),1)
        if debug:
            diagnostics.update(preview=overlay, ms=round(1000*(perf_counter()-start),2))
        self.debug = diagnostics
        return out

    @staticmethod
    def _source_visibility(frame, top, bottom):
        # The restored face can look plausible even when the real eye is covered.
        outline = np.rint(np.vstack((top,bottom[-2:0:-1]))).astype(np.int32)
        x,y,w,h = cv2.boundingRect(outline)
        if x<0 or y<0 or w<4 or h<2 or x+w>frame.shape[1] or y+h>frame.shape[0]:
            return 0.
        mask = np.zeros((h,w),np.uint8)
        cv2.fillPoly(mask,[outline-[x,y]],255)
        values = cv2.cvtColor(frame[y:y+h,x:x+w],cv2.COLOR_BGR2GRAY)[mask!=0]
        if values.size<8:
            return 0.
        return ramp(float(values.std()),4.,13.)*(1.-ramp(float(np.mean(values>244)),.18,.55))

    @staticmethod
    def _render(patch, top, bot, brow, axis, down, w, target, tt, idx, s, gain, info, debug):
        start = perf_counter() if debug else 0
        yy,xx = grid(*patch.shape[:2])
        mid = (top[0]+top[-1])*.5
        dx,dy = (xx-mid[0])/w,(yy-mid[1])/w
        u,v = dx*axis[0]+dy*axis[1], dx*down[0]+dy*down[1]
        def curve(points):
            a = (points-mid)/w
            xxp, yyp = a@axis, a@down
            if np.any(np.diff(xxp)>.025):
                return None
            order = np.argsort(xxp)
            return np.interp(u,xxp[order],yyp[order]).astype(np.float32)
        hi,lo,br = curve(top),curve(bot),curve(brow)
        if hi is None or lo is None or br is None or np.any((lo-hi)[abs(u)<.36]<-.005):
            info["reason"] = "contour folded"
            return None
        midlid = (hi+lo)*.5
        cap = bump(u/.64)
        eye = bump((v-midlid)/.32)*cap
        photo = any(s[k] for k in GROUPS["Orbit"]+GROUPS["Lashes"]+GROUPS["Sclera"]+
                    GROUPS["Optics"][1:8])
        geo = any(s[k] for k in GROUPS["Morph"]+GROUPS["Brows"])
        iris_on = any(s[k] for k in GROUPS["Optics"][:8]+GROUPS["Sclera"])
        aperture = ramp((v-hi)*w,0,1.4)*ramp((lo-v)*w,0,1.4)*bump((u/.51)**3)
        iris = None
        gray = cv2.cvtColor(patch,cv2.COLOR_BGR2GRAY).astype(np.float32)
        # Low contrast and predominantly clipped patches provide little evidence of a visible eye.
        inside = gray[aperture>.15]
        if inside.size<5 or np.ptp(inside)<10 or np.mean(inside>247)>.35:
            info["reason"] = "low eye detail or glare"
            return None
        if iris_on and len(target)>=idx+5:
            corners = tt[0]-tt[-1]
            tw = float(np.linalg.norm(corners))
            if tw>4:
                tx = corners/tw
                ty = np.array([-tx[1],tx[0]])
                if np.dot(ty,down)<0:
                    ty *= -1
                # Transfer normalized iris position into this frame's restored canthus basis.
                offsets = (target[idx:idx+5,:2]-(tt[0]+tt[-1])*.5)/tw
                cu,cv = float(offsets[0]@tx),float(offsets[0]@ty)
                ru,rv = .5*np.ptp(offsets[1:]@tx),.5*np.ptp(offsets[1:]@ty)
                if .08<ru<.32 and .08<rv<.32 and abs(cu)<.39:
                    radius = np.sqrt(((u-cu)/ru)**2+((v-cv)/rv)**2)
                    core = gray[(radius<.77)&(aperture>.35)]
                    white = gray[(radius>1.15)&(aperture>.4)]
                    if core.size>=3 and white.size>=3:
                        evidence = float(ramp(float(white.mean()-core.mean()),5,26))
                        if evidence>.03:
                            iris = radius,cu,cv,evidence
                            info["iris"] = round(evidence,2)
                            info["iris_xy"] = tuple(np.rint(mid+w*(cu*axis+cv*down)).astype(int))
        if iris_on and iris is None:
            info["iris"] = "insufficient evidence"
        if debug:
            tint = np.zeros_like(patch)
            tint[:,:,1] = np.rint(180*aperture).astype(np.uint8)
            if iris is not None:
                tint[:,:,0] = np.rint(220*aperture*(iris[0]<1)*iris[3]).astype(np.uint8)
            info["tint"] = tint
        src = patch
        if photo:
            f = patch.astype(np.float32)
            delta = np.zeros_like(f)
            # Preserve speculars and avoid processing deep shadows as visible tissue.
            light = ramp(gray,9,37)*(1.-ramp(gray,195,237))
            narrow = bump(u/.51)
            if any(s[k] for k in GROUPS["Orbit"]+GROUPS["Lashes"]):
                smooth = cv2.GaussianBlur(gray,(0,0),max(.8,w*.075))
                shade = _clip(smooth-gray+12,0,32)
                below = ramp((v-lo)*w,.8,2.7)
                above = ramp((hi-v)*w,.8,2.7)*ramp((v-br)*w,2,5)
                dark = gray < smooth+2
                skin = ramp(f[:,:,2]-f[:,:,0],-5,15)*light
                orbit = narrow*skin*shade*(
                    below*(.72*s["under_light"]*bump((v-lo-.17)/.17)
                           +.65*s["trough"]*bump((v-lo-.24+.11*u)/.13))
                    +above*.60*s["upper_shadow"]*bump((v-hi+.13)/.13))
                orbit += narrow*skin*below*bump((v-lo-.17)/.15)*s["texture"]*_clip(smooth-gray,-9,9)*.55
                lash = narrow*dark*_clip(smooth-gray,0,40)*light*(
                    (s["upper_lash"]+s["outer_lash"]*ramp(u,-.05,.4))*bump((v-hi)/.065)
                    +s["lower_lash"]*bump((v-lo)/.05))*.55
                delta += (orbit-lash)[:,:,None]
            if iris is not None:
                rad,cu,cv,confidence = iris
                iris_mask = aperture*light*ramp(rad,.40,.68)*(1-ramp(rad,.86,1.08))*confidence
                chroma = f-gray[:,:,None]
                mean = float(np.sum(gray*iris_mask)/max(1e-5,float(iris_mask.sum())))
                lum = 16*s["iris_brightness"]+_clip(gray-mean,-45,45)*s["iris_contrast"]*.42
                if s["iris_clarity"]:
                    lum += _clip(gray-cv2.GaussianBlur(gray,(3,3),0),-15,15)*s["iris_clarity"]*.65
                changes = chroma*(.55*s["iris_saturation"]) + lum[:,:,None]
                changes += np.array([-8.,0.,5.],np.float32)*s["iris_warmth"]
                if s["iris_recolor"]:
                    color = np.array([int(s["color"][i:i+2],16) for i in (5,3,1)],np.float32)
                    target_chroma = color - np.dot(color,[.114,.587,.299])
                    changes += (_clip(target_chroma,-65,65)-chroma)*s["iris_recolor"]*.72
                delta += iris_mask[:,:,None]*changes
                if s["ring_strength"]:
                    band = (.045+.10*s["ring_width"]+.07*s["ring_softness"])
                    ring = bump((rad-.91)/band)*s["ring_strength"]*aperture*light*confidence
                    delta -= (ring*12)[:,:,None]
                if any(s[k] for k in GROUPS["Sclera"]):
                    sclera = aperture*light*ramp(rad,1.10,1.30)*ramp(gray,52,118)*confidence*bump(u/.48)
                    neutral = -chroma*(.40*s["sclera_neutral"])
                    neutral[:,:,2] -= np.maximum(0,f[:,:,2]-.5*(f[:,:,0]+f[:,:,1]))*.5*s["sclera_red"]
                    delta += sclera[:,:,None]*(neutral+11*s["sclera_light"])
            # Fade the outermost two ROI pixels, including at large roll.
            feather = roi_feather(*gray.shape)
            src = _clip(np.rint(f+gain*delta*feather[:,:,None]),0,255).astype(np.uint8)
        if debug:
            info["photo_and_masks_ms"] = round((perf_counter()-start)*1000,2)
            start = perf_counter()
        if geo or (iris is not None and s["iris_size"]):
            # One compact inverse field shared by all geometric controls.
            du = eye*u*(.115*s["width"]+.045*s["almond"])
            central = bump(u/.5)
            lid_zone = ramp((v-br)*w,1.2,3.8)
            dv = (s["lower_open"]*.37*np.maximum(lo-midlid,0)*bump((v-lo)/.12)
                  -s["upper_open"]*.42*np.maximum(midlid-hi,0)*bump((v-hi)/.12))*central
            dv += (-.038*s["upper_arch"]*bump((v-hi)/.11)
                   +.029*s["lower_curve"]*bump((v-lo)/.11))*central
            dv -= (.063*s["outer_tilt"]*bump((u-.45)/.23)
                   +.046*s["inner_tilt"]*bump((u+.45)/.20))*bump((v-midlid)/.19)
            dv += -.034*s["almond"]*u*bump(u/.63)*bump((v-midlid)/.22)
            du, dv = du*lid_zone,dv*lid_zone
            brow_field = bump((v-br)/.17)*bump(u/.64)*ramp((hi-v)*w,1.6,4.)
            dv -= brow_field*(.051*s["brow_lift"]+.052*s["brow_arch"]*bump((u-.08)/.34)
                               +.073*s["brow_tail"]*ramp(u,-.10,.38)
                               +.053*s["brow_inner"]*(1.-ramp(u,-.34,.05)))
            if iris is not None and s["iris_size"]:
                rad,cu,cv,confidence = iris
                dilation = .14*s["iris_size"]*confidence*(1.-ramp(rad,.86,1.35))*aperture
                # A small iris never borrows pixels across a lid on outward sampling.
                room = np.maximum(0., np.minimum(v-hi,lo-v))
                dilation = np.sign(dilation)*np.minimum(np.abs(dilation),.45*room/(np.abs(v-cv)+1e-5))
                du += (u-cu)*dilation
                dv += (v-cv)*dilation
            amount = w*gain*roi_feather(*gray.shape)
            dx = amount*(axis[0]*du+down[0]*dv)
            dy = amount*(axis[1]*du+down[1]*dv)
            # Infinity-norm contraction bound keeps the aggregate map injective.
            slope = max(float(np.abs(np.diff(a,axis=1)).max()+np.abs(np.diff(a,axis=0)).max())
                        for a in (dx,dy))
            scale = min(1.,.78/max(1e-6,slope),.075*w/max(.001,np.abs(dx).max(),np.abs(dy).max()))
            src = cv2.remap(src,xx-dx*scale,yy-dy*scale,cv2.INTER_LINEAR,borderMode=cv2.BORDER_REPLICATE)
            if debug:
                tint[:,:,2] = np.rint(210*np.minimum(1,np.hypot(dx,dy)*scale)).astype(np.uint8)
                info["max_px"] = round(float(max(np.abs(dx).max(),np.abs(dy).max())*scale),2)
                info["warp_ms"] = round((perf_counter()-start)*1000,2)
        return src

