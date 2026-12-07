// empirical probe: suppression behavior vs noise amplitude and tone+noise mixtures
use nnnoiseless::DenoiseState;
fn main() {
    for &amp in &[0.4f32, 0.1, 0.03, 0.01] {
        let mut st = DenoiseState::new();
        let mut seed = 0x12345u32;
        let frame = DenoiseState::FRAME_SIZE;
        let mut inp = [0.0f32; 480];
        let mut out = [0.0f32; 480];
        // warmup 100 frames
        for _ in 0..100 {
            for i in 0..frame {
                seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
                inp[i] = (seed as f32 / u32::MAX as f32 - 0.5) * 2.0 * amp * 32768.0;
            }
            st.process_frame(&mut out, &inp);
        }
        let mut ie = 0.0f64; let mut oe = 0.0f64;
        for _ in 0..100 {
            for i in 0..frame {
                seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
                inp[i] = (seed as f32 / u32::MAX as f32 - 0.5) * 2.0 * amp * 32768.0;
            }
            st.process_frame(&mut out, &inp);
            ie += inp.iter().map(|s| (*s as f64).powi(2)).sum::<f64>();
            oe += out.iter().map(|s| (*s as f64).powi(2)).sum::<f64>();
        }
        let ratio_db = 10.0 * (oe / ie).log10();
        println!("noise amplitude {amp:5.2}: suppression {ratio_db:6.1} dB");
    }
    // tone + noise mixture: SNR improvement
    for &noise_amp in &[0.02f32, 0.05] {
        let mut st = DenoiseState::new();
        let mut seed = 0x54321u32;
        let frame = DenoiseState::FRAME_SIZE;
        let mut inp = [0.0f32; 480];
        let mut out = [0.0f32; 480];
        let mut phase = 0.0f32;
        for f in 0..300 {
            for i in 0..frame {
                seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
                let noise = (seed as f32 / u32::MAX as f32 - 0.5) * 2.0 * noise_amp;
                phase += 1.0;
                let tone = (2.0 * std::f32::consts::PI * 220.0 * phase / 48000.0).sin() * 0.3;
                inp[i] = (noise + tone) * 32768.0;
            }
            st.process_frame(&mut out, &inp);
            if f >= 200 {
                // steady-state: measure output noise floor during... approximation: correlate tone out vs in
            }
        }
    }
    println!("done");
}
