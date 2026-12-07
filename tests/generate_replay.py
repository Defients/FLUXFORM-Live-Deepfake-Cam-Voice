import cv2 as cv
import numpy as np
import sys
from pathlib import Path
from mediapipe import solutions

def draw(alt):
    # Entirely procedural test art. The model is never supplied a human photo.
    a=np.full((512,512,3),(126,123,110),np.uint8)
    def e(x,y,w,h,c, angle=0): cv.ellipse(a,(x,y),(w,h),angle,0,360,c,-1,cv.LINE_AA)
    def poly(p,c): cv.fillPoly(a,[np.array(p)],c,cv.LINE_AA)
    skin=(160,183,221) if not alt else (123,155,193)
    shade=(123,145,194) if not alt else (92,118,155)
    light=(176,202,235) if not alt else (147,175,215)
    hair=(50,40,37) if not alt else (73,82,120)
    e(256,544,215,126,(78,67,63))
    e(256,420,55,75,shade)
    e(256,227,150,175,hair)
    for x in (131,381): e(x,256,26,42,shade)
    e(256,243,127,156,shade)
    e(255,235,120,151,skin)
    for i in range(16):
        c=tuple(round(s+(l-s)*(i+1)/19) for s,l in zip(skin,light))
        e(247,229,106-i*4,133-i*4,c)
    e(245,136,113,35,hair,-10)
    e(151,190,25,90,hair,12)
    e(360,166,23,77,hair,-16)
    for x,flag in ((204,1),(308,-1)):
        e(x,209,39,9,(67,55,49),flag*4)
        e(x,239,36,16,(109,111,145))
        e(x,239,32,12,(219,219,223))
        e(x,239,13,12,(59,112,91) if not alt else (108,76,49))
        e(x,239,7,8,(37,39,40))
        e(x+3,235,3,3,(244,244,244))
        e(x,242,30,3,(202,201,209))
    poly([(254,214),(236,280),(222,287),(240,298),(268,296),(286,286),(270,274),(265,217)],shade)
    e(250,270,12,37,light)
    e(254,286,22,13,skin)
    e(238,291,7,4,(87,96,120)); e(271,289,6,4,(87,96,120))
    e(258,329,43,15,(115,114,180))
    e(258,326,40,8,(85,84,121))
    e(257,326,31,4,(191,204,212))
    return cv.GaussianBlur(a,(3,3),.67)

with solutions.face_mesh.FaceMesh(static_image_mode=True,refine_landmarks=True,min_detection_confidence=.35) as f:
    for i in range(2):
        a=draw(i)
        result=f.process(cv.cvtColor(a,cv.COLOR_BGR2RGB))
        print("face",i,bool(result.multi_face_landmarks))
        cv.imwrite(str(Path(sys.argv[1])/("art%d.png"%i)),a)

