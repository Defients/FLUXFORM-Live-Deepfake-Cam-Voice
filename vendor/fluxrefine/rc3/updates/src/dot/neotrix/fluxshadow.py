"""Experimental lower-face shadow lift; no source-face pixels or extra inference."""
import cv2
import numpy as np

def apply(frame, points, strength):
    """Return (frame, changed pixels). Only tracked interior skin-like pixels qualify."""
    if strength <= 0 or points is None or frame.dtype != np.uint8 or frame.ndim != 3 or frame.shape[2] != 3:
        return frame, 0
    p = np.asarray(points, dtype=np.float32)
    if p.ndim != 2 or p.shape[0] < 468 or p.shape[1] != 2 or not np.isfinite(p).all():
        return frame, 0
    oval = (10,338,297,332,284,251,389,356,454,323,361,288,397,365,379,378,400,377,152,148,176,149,150,136,172,58,132,93,234,127,162,21,54,103,67,109)
    eye = (p[263]+p[362]-p[33]-p[133])*.5
    scale = float(np.linalg.norm(eye))
    if scale < 24:
        return frame, 0
    axis = eye/scale
    down = np.array([-axis[1],axis[0]],np.float32)
    if down[1] < .70:
        return frame, 0
    mid = (p[33]+p[133]+p[362]+p[263])*.25
    yaw = abs(float((p[4]-mid)@axis))/scale
    if yaw >= .38:
        return frame, 0
    nose, chin = p[4],p[152]
    mouth = (p[13]+p[17]+p[61]+p[291])*.25
    height = float((chin-nose)@down)
    if height < .35*scale:
        return frame, 0
    h,w = frame.shape[:2]
    outline = p[list(oval)]
    lo,hi = outline.min(0),outline.max(0)
    if np.any(lo<1) or hi[0]>=w-1 or hi[1]>=h-1:
        return frame,0
    x0,y0 = np.floor(lo).astype(int)
    x1,y1 = np.ceil(hi).astype(int)+1
    if (x1-x0)*(y1-y0)>1000000:
        return frame,0
    roi = frame[y0:y1,x0:x1]
    # Work on a bounded grid. Only the correction field is resized, never the image output.
    factor = min(1.,144./max(roi.shape[:2]))
    gw,gh = max(1,round(roi.shape[1]*factor)),max(1,round(roi.shape[0]*factor))
    if min(gw,gh)<16:
        return frame,0
    sx,sy = gw/roi.shape[1],gh/roi.shape[0]
    small = cv2.resize(roi,(gw,gh),interpolation=cv2.INTER_AREA)
    lab = cv2.cvtColor(small,cv2.COLOR_BGR2YCrCb).astype(np.float32)
    lum = lab[:,:,0]
    xx = (np.arange(gw,dtype=np.float32)+.5)/sx+x0-.5
    yy = (np.arange(gh,dtype=np.float32)+.5)/sy+y0-.5
    u=(xx[None,:]-mouth[0])*axis[0]+(yy[:,None]-mouth[1])*axis[1]
    v=(xx[None,:]-nose[0])*down[0]+(yy[:,None]-nose[1])*down[1]
    mv=float((mouth-nose)@down)
    mouth_w=max(.16*scale,float(np.linalg.norm(p[61]-p[291]))*.64)
    mouth_h=max(.10*scale,float(np.linalg.norm(p[13]-p[17]))*.8+.06*scale)
    mouth_dist=(u/mouth_w)**2+((v-mv)/mouth_h)**2
    inside=np.zeros((gh,gw),np.uint8)
    poly=np.rint((outline-[x0,y0])*[sx,sy]).astype(np.int32)
    cv2.fillPoly(inside,[poly],1)
    dist=cv2.distanceTransform(inside,cv2.DIST_L2,3)
    edge=np.clip((dist-1.5)/max(2.,scale*factor*.08),0,1)
    # Mid-cheek reference: same current output, robust samples, not the raw camera.
    ref=(inside!=0)&(v>-.18*scale)&(v<.10*scale)&(np.abs(u)>.28*scale)&(np.abs(u)<.75*scale)&(lum>70)&(lum<230)&(lab[:,:,1]>130)&(lab[:,:,2]<135)&(edge>.7)
    if np.count_nonzero(ref)<max(12,gw*gh*.008):
        return frame,0
    target=np.median(lab[ref],axis=0)
    skin=(np.abs(lab[:,:,1]-target[1])<19)&(np.abs(lab[:,:,2]-target[2])<19)&(lum>55)&(lum<225)
    # Protect lips, nose, jaw silhouette and very dark/saturated pixels.
    zone=np.clip((v-.09*scale)/(.10*scale),0,1)*edge
    zone*=np.clip((mouth_dist-1.15)/1.15,0,1)
    zone*=np.clip((height-v)/(.12*scale),0,1)
    # Low-frequency deficit, not a texture replacement. Smooth the correction only.
    base=cv2.GaussianBlur(lum,(0,0),max(1.,.045*scale*factor))
    deficit=np.clip((target[0]-base-10)*.40,0,20)
    pose=float(np.clip((.38-yaw)/.14,0,1))
    field=(deficit*zone*skin*float(np.clip(strength,0,1))*pose).astype(np.float32)
    field=cv2.GaussianBlur(field,(3,3),.6)*zone
    if not np.any(field>=.5):
        return frame,0
    lift=cv2.resize(field,(roi.shape[1],roi.shape[0]),interpolation=cv2.INTER_LINEAR)
    # Full-resolution gate prevents lifting dark headset/hair pixels and highlights.
    full=cv2.cvtColor(roi,cv2.COLOR_BGR2YCrCb)
    gate=(full[:,:,0]>55)&(full[:,:,0]<225)&(np.abs(full[:,:,1].astype(np.float32)-target[1])<19)&(np.abs(full[:,:,2].astype(np.float32)-target[2])<19)
    # Equal-channel lift retains local texture and channel differences unless near clipping.
    amount=np.minimum(np.rint(lift*gate),255-roi.max(axis=2)).astype(np.uint8)
    changed=int(np.count_nonzero(amount))
    if not changed:
        return frame,0
    out=frame.copy()
    out[y0:y1,x0:x1]=roi+amount[:,:,None]
    return out,changed
