// speech-in-noise probe: tone+noise mixture — does tone survive while noise drops?
use nnnoiseless::DenoiseState;

fn measure(sig: &[f32], freq: f32, rate: f32) -> (f64, f64) {
    // tone energy via coherent detection at freq; residual = noise
    let mut re = 0.0f64;
    let mut im = 0.0f64;
    for (i, s) in sig.iter().enumerate() {
        let ph = 2.0 * std::f64::consts::PI * freq as f64 * i as f64 / rate as f64;
        re += *s as f64 * ph.cos();
        im -= *s as f64 * ph.sin();
    }
    let n = sig.len() as f64;
    let tone_power = 2.0 * (re * re + im * im).sqrt() / n; // amplitude estimate
    let tone_energy = tone_power * tone_power / 2.0;
    let total: f64 = sig.iter().map(|s| (*s as f64).powi(2)).sum::<f64>() / n;
    (tone_energy, (total - tone_energy).max(1e-12))
}

fn main() {
    for &noise_amp in &[0.02f32, 0.05, 0.1] {
        let mut st = DenoiseState::new();
        let mut seed = 0x54321u32;
        let frame = DenoiseState::FRAME_SIZE;
        let mut inp = [0.0f32; 480];
        let mut out = [0.0f32; 480];
        let mut phase = 0.0f32;
        let mut in_sig = Vec::new();
        let mut out_sig = Vec::new();
        for f in 0..300 {
            for i in 0..frame {
                seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
                let noise = (seed as f32 / u32::MAX as f32 - 0.5) * 2.0 * noise_amp;
                let t = phase;
                phase += 1.0;
                let tone = (2.0 * std::f32::consts::PI * 220.0 * t / 48000.0).sin() * 0.3;
                inp[i] = (noise + tone) * 32768.0;
            }
            st.process_frame(&mut out, &inp);
            if f >= 200 {
                in_sig.extend_from_slice(&inp);
                out_sig.extend_from_slice(&out);
            }
        }
        let (it, ino) = measure(&in_sig, 220.0, 48000.0);
        let (ot, ono) = measure(&out_sig, 220.0, 48000.0);
        println!(
            "noise {noise_amp:4.2}: tone {0:5.1} dB  noise-floor {1:5.1} dB  SNR improvement {2:+5.1} dB",
            10.0 * (ot / it).log10(),
            10.0 * (ono / ino).log10(),
            10.0 * ((ot / ono) / (it / ino)).log10()
        );
    }
}
