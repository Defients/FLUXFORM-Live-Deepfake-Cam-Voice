# FLUX//NULLTRIX III — Performance Atlas

Status: corrected RENDER-layer 1280x720 evidence. One trial per row unless explicitly noted; this is not release-grade statistical qualification. The pre-NULLTRIX variant is a partial historical reconstruction because recovery lacks a complete historical RC3 overlay.

## Core matrix (8 s measurement, 3 s warmup, one trial)

| workload | variant | unique processed FPS | processing ms | offer ms | render critical ms | COSMETRIX ms | GPEN fwd samples | qualified |
|---|---:|---:|---:|---:|---:|---:|---:|---|
| gpen0 | pre-nulltrix | 23.07 | 36.00 | 6.77 | 42.77 | 0.00 | 167 | True |
| gpen0 | gen2 | 29.45 | 27.51 | 6.01 | 33.52 | 0.01 | 0 | True |
| gpen0 | gen3-current | 35.67 | 27.47 | 0.20 | 27.67 | 0.00 | 0 | True |
| gpen1 | gen3-current | 27.93 | 35.22 | 0.20 | 35.42 | 0.01 | 201 | True |
| gpen1 | pre-nulltrix | 25.55 | 33.32 | 5.43 | 38.75 | 0.00 | 183 | True |
| gpen1 | gen2 | 22.50 | 38.56 | 5.46 | 44.01 | 0.01 | 162 | True |
| gpen70 | pre-nulltrix | 24.01 | 35.63 | 5.60 | 41.23 | 0.00 | 172 | True |
| gpen70 | gen2 | 27.05 | 31.38 | 5.21 | 36.58 | 0.01 | 195 | True |
| gpen70 | gen3-current | 30.86 | 31.88 | 0.18 | 32.07 | 0.00 | 220 | True |
| refinement_active | gen3-current | 14.66 | 67.57 | 0.20 | 67.77 | 0.01 | 106 | True |
| refinement_active | gen2 | 13.25 | 68.53 | 6.24 | 74.77 | 0.01 | 83 | True |
| refinement_active | pre-nulltrix | 13.83 | 65.76 | 6.12 | 71.88 | 0.01 | 100 | True |
| makeup_active | gen2 | 15.51 | 39.41 | 24.53 | 63.94 | 14.73 | 113 | True |
| makeup_active | pre-nulltrix | 16.04 | 38.37 | 23.51 | 61.88 | 14.67 | 117 | True |
| makeup_active | gen3-current | 17.09 | 39.68 | 18.32 | 58.00 | 14.93 | 125 | True |
| cosmetic_zero | gen3-current | 25.79 | 38.09 | 0.25 | 38.34 | 0.01 | 187 | True |
| cosmetic_zero | pre-nulltrix | 22.62 | 37.80 | 5.94 | 43.74 | 0.01 | 161 | True |
| cosmetic_zero | gen2 | 23.52 | 36.05 | 6.00 | 42.05 | 0.01 | 168 | True |
| cosmetic_mixed | pre-nulltrix | 19.25 | 37.86 | 13.57 | 51.43 | 6.41 | 138 | True |
| cosmetic_mixed | gen2 | 19.89 | 36.58 | 13.25 | 49.83 | 6.53 | 143 | True |
| cosmetic_mixed | gen3-current | 20.92 | 38.94 | 8.36 | 47.29 | 7.15 | 152 | True |

## Isolated output-validation optimization (two matched trials)

| variant | FPS values | FPS mean | offer ms values | offer mean | critical ms mean |
|---|---:|---:|---:|---:|---:|
| gen2 | 27.38, 23.29 | 25.34 | 6.30, 7.87 | 7.084 | 39.11 |
| gen3-current | 30.37, 30.35 | 30.36 | 0.23, 0.22 | 0.228 | 32.45 |

## Interpretation

- Generation III exact validation reuse reduced the isolated offer boundary from 7.08 ms to 0.23 ms mean for zero-cosmetic frames.
- In active makeup, the offer boundary remains substantial because COSMETRIX itself is real work: Gen2 offer 24.53 ms with COSMETRIX mean 14.73 ms; Gen3 offer 18.32 ms with COSMETRIX mean 14.93 ms. The validation improvement is visible, but active cosmetics remain the dominant renderer-boundary opportunity.
- `refinement_active` remains in the 13–15 FPS class. GPEN crop processing, crop FaceMesh/mouth/ocular refinement and composite/readback dominate; output validation was already a small fraction of that workload.
- The pre-nulltrix `gpen0` row executed 167 measured GPEN-forward samples despite zero strength; Gen2/Gen3 executed zero. This is direct confirmation of the Generation I/II zero-inference correction under the corrected harness.
- Rows are single-trial and vulnerable to machine variance. Do not publish them as application FPS.

## Missing qualification

1080p, repeated multi-trial active-profile statistics, application/GUI presentation, VOXTRIX/combined operation, endurance and full release gates remain incomplete.
