use std::f64::consts::PI;

#[no_mangle]
pub extern "C" fn sequence_media_core_api_version() -> u32 {
    1
}

#[no_mangle]
pub extern "C" fn sequence_transition_curve(kind: u32, progress: f64) -> f64 {
    let clamped = progress.clamp(0.0, 1.0);
    match kind {
        1 => clamped * clamped * (3.0 - 2.0 * clamped),
        2 => (1.0 - (clamped * PI).cos()) * 0.5,
        _ => clamped,
    }
}

#[no_mangle]
pub extern "C" fn sequence_estimate_output_bytes(
    duration_seconds: f64,
    video_kilobits_per_second: u32,
    audio_kilobits_per_second: u32,
) -> u64 {
    if !duration_seconds.is_finite() || duration_seconds <= 0.0 {
        return 0;
    }

    let total_bits_per_second =
        (video_kilobits_per_second as u64 + audio_kilobits_per_second as u64) * 1_000;
    (duration_seconds * total_bits_per_second as f64 / 8.0).round() as u64
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn transition_curves_stay_in_range() {
        for kind in 0..=2 {
            for step in 0..=100 {
                let value = sequence_transition_curve(kind, step as f64 / 100.0);
                assert!((0.0..=1.0).contains(&value));
            }
        }
    }

    #[test]
    fn output_size_estimate_uses_both_streams() {
        assert_eq!(sequence_estimate_output_bytes(10.0, 1_000, 200), 1_500_000);
    }
}

