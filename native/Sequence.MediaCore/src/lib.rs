mod dsp;
mod spectral;

use dsp::{Biquad, DeEsser, Dynamics, Limiter, Room, Shape};
use spectral::{Denoiser, Loudness, Stretcher};
use std::f64::consts::PI;

#[no_mangle]
pub extern "C" fn sequence_media_core_api_version() -> u32 {
    2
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

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Slot {
    pub kind: u32,
    pub values: [f32; 16],
}

enum State {
    Empty,
    Equalizer([Biquad; 3]),
    Filter(Biquad),
    Dynamics(Dynamics),
    Limiter(Limiter),
    Room(Room),
    Parametric([Biquad; 4]),
    DeEsser(DeEsser),
    Denoise(Denoiser),
}

pub struct Chain {
    rate: f64,
    channels: usize,
    states: Vec<(u32, State)>,
}

impl Chain {
    fn fresh(&self, kind: u32) -> State {
        match kind {
            1 => State::Equalizer([Biquad::default(); 3]),
            2 | 3 => State::Filter(Biquad::default()),
            4 | 5 => State::Dynamics(Dynamics::default()),
            6 => State::Limiter(Limiter::new(self.rate, self.channels)),
            7 => State::Room(Room::new(self.rate, self.channels)),
            8 => State::Parametric([Biquad::default(); 4]),
            9 => State::DeEsser(DeEsser::new()),
            10 => State::Denoise(Denoiser::new(self.channels)),
            _ => State::Empty,
        }
    }

    fn process(&mut self, samples: &mut [f32], slots: &[Slot]) {
        let (rate, channels) = (self.rate, self.channels);
        self.states.truncate(slots.len());
        for (index, slot) in slots.iter().enumerate() {
            if index >= self.states.len() || self.states[index].0 != slot.kind {
                let state = self.fresh(slot.kind);
                if index >= self.states.len() {
                    self.states.push((slot.kind, state));
                } else {
                    self.states[index] = (slot.kind, state);
                }
            }

            let v = |at: usize| slot.values[at] as f64;
            match &mut self.states[index].1 {
                State::Equalizer(filters) => {
                    for (filter, (frequency, at)) in filters.iter_mut().zip([(120.0, 0), (1000.0, 1), (8000.0, 2)]) {
                        if v(at) == 0.0 {
                            continue;
                        }
                        filter.set(Shape::Peaking, rate, frequency, 1.0, v(at));
                        run(filter, samples, channels);
                    }
                }
                State::Filter(filter) => {
                    filter.set(if slot.kind == 2 { Shape::HighPass } else { Shape::LowPass }, rate, v(0).max(10.0), std::f64::consts::FRAC_1_SQRT_2, 0.0);
                    run(filter, samples, channels);
                }
                State::Dynamics(dynamics) if slot.kind == 4 => dynamics.gate(samples, channels, rate, v(0)),
                State::Dynamics(dynamics) => dynamics.compress(samples, channels, rate, v(0), v(1), v(2), v(3), v(4)),
                State::Limiter(limiter) => limiter.process(samples, channels, rate, v(0)),
                State::Room(room) => room.process(samples, channels, v(0)),
                State::Parametric(bands) => {
                    for (band, filter) in bands.iter_mut().enumerate() {
                        let gain = v(band * 3 + 1);
                        if gain == 0.0 {
                            continue;
                        }
                        let shape = match band {
                            0 => Shape::LowShelf,
                            3 => Shape::HighShelf,
                            _ => Shape::Peaking,
                        };
                        filter.set(shape, rate, v(band * 3), v(band * 3 + 2), gain);
                        run(filter, samples, channels);
                    }
                }
                State::DeEsser(esser) => esser.process(samples, channels, rate, v(0), v(1), v(2)),
                State::Denoise(denoiser) => denoiser.process(samples, v(0), v(1)),
                State::Empty => {}
            }
        }
    }
}

fn run(filter: &mut Biquad, samples: &mut [f32], channels: usize) {
    for frame in samples.chunks_mut(channels) {
        for (channel, value) in frame.iter_mut().enumerate() {
            *value = filter.run(*value as f64, channel) as f32;
        }
    }
}

fn latency(slots: &[Slot], rate: f64) -> usize {
    slots
        .iter()
        .map(|slot| match slot.kind {
            6 => (rate * 0.005).ceil() as usize + 1,
            10 => Denoiser::LATENCY,
            _ => 0,
        })
        .sum()
}

#[no_mangle]
pub extern "C" fn sequence_chain_new(rate: f64, channels: u32) -> *mut Chain {
    Box::into_raw(Box::new(Chain { rate, channels: (channels as usize).clamp(1, dsp::CHANNELS), states: Vec::new() }))
}

/// # Safety
/// `chain` must come from `sequence_chain_new` and not be used afterwards.
#[no_mangle]
pub unsafe extern "C" fn sequence_chain_free(chain: *mut Chain) {
    if !chain.is_null() {
        drop(Box::from_raw(chain));
    }
}

/// # Safety
/// `samples` must hold `frames` interleaved frames and `slots` must hold `count` slots.
#[no_mangle]
pub unsafe extern "C" fn sequence_chain_process(chain: *mut Chain, samples: *mut f32, frames: u32, slots: *const Slot, count: u32) {
    if chain.is_null() || samples.is_null() || (slots.is_null() && count > 0) {
        return;
    }
    let chain = &mut *chain;
    let samples = std::slice::from_raw_parts_mut(samples, frames as usize * chain.channels);
    let slots = if count == 0 { &[][..] } else { std::slice::from_raw_parts(slots, count as usize) };
    chain.process(samples, slots);
}

/// # Safety
/// `slots` must hold `count` slots.
#[no_mangle]
pub unsafe extern "C" fn sequence_chain_latency(slots: *const Slot, count: u32, rate: f64) -> u32 {
    if slots.is_null() || count == 0 {
        return 0;
    }
    latency(std::slice::from_raw_parts(slots, count as usize), rate) as u32
}

#[no_mangle]
pub extern "C" fn sequence_loudness_new(rate: f64, channels: u32) -> *mut Loudness {
    Box::into_raw(Box::new(Loudness::new(rate, (channels as usize).max(1))))
}

/// # Safety
/// `meter` must come from `sequence_loudness_new` and not be used afterwards.
#[no_mangle]
pub unsafe extern "C" fn sequence_loudness_free(meter: *mut Loudness) {
    if !meter.is_null() {
        drop(Box::from_raw(meter));
    }
}

/// # Safety
/// `samples` must hold `frames` interleaved frames for the meter's channel count.
#[no_mangle]
pub unsafe extern "C" fn sequence_loudness_add(meter: *mut Loudness, samples: *const f32, frames: u32, channels: u32) {
    if meter.is_null() || samples.is_null() {
        return;
    }
    (*meter).add(std::slice::from_raw_parts(samples, frames as usize * channels as usize));
}

/// # Safety
/// `meter` must come from `sequence_loudness_new`.
#[no_mangle]
pub unsafe extern "C" fn sequence_loudness_read(meter: *const Loudness, which: u32) -> f64 {
    if meter.is_null() {
        return -144.0;
    }
    let meter = &*meter;
    match which {
        0 => meter.integrated(),
        1 => meter.momentary(),
        2 => meter.short_term(),
        3 => meter.peak(),
        _ => meter.rate(),
    }
}

#[no_mangle]
pub extern "C" fn sequence_stretch_new(channels: u32) -> *mut Stretcher {
    Box::into_raw(Box::new(Stretcher::new((channels as usize).max(1))))
}

/// # Safety
/// `stretcher` must come from `sequence_stretch_new` and not be used afterwards.
#[no_mangle]
pub unsafe extern "C" fn sequence_stretch_free(stretcher: *mut Stretcher) {
    if !stretcher.is_null() {
        drop(Box::from_raw(stretcher));
    }
}

/// # Safety
/// `stretcher` must come from `sequence_stretch_new`.
#[no_mangle]
pub unsafe extern "C" fn sequence_stretch_reset(stretcher: *mut Stretcher, position: f64) {
    if !stretcher.is_null() {
        (*stretcher).reset(position);
    }
}

/// # Safety
/// `source` must hold `source_frames` interleaved frames and `output` must hold `output_frames`.
#[no_mangle]
pub unsafe extern "C" fn sequence_stretch_render(stretcher: *mut Stretcher, source: *const f32, source_frames: u64, channels: u32, rate: f64, output: *mut f32, output_frames: u32) {
    if stretcher.is_null() || source.is_null() || output.is_null() {
        return;
    }
    let source = std::slice::from_raw_parts(source, source_frames as usize * channels as usize);
    let output = std::slice::from_raw_parts_mut(output, output_frames as usize * channels as usize);
    (*stretcher).render(source, source_frames as usize, rate, output);
}

/// # Safety
/// `samples` must hold `size` mono samples (a power of two) and `bins` must hold `size / 2`.
#[no_mangle]
pub unsafe extern "C" fn sequence_spectrum(samples: *const f32, size: u32, bins: *mut f32) {
    if samples.is_null() || bins.is_null() || !size.is_power_of_two() {
        return;
    }
    spectral::spectrum(std::slice::from_raw_parts(samples, size as usize), std::slice::from_raw_parts_mut(bins, size as usize / 2));
}

/// # Safety
/// `reference` and `other` must hold `reference_length` and `other_length` samples.
#[no_mangle]
pub unsafe extern "C" fn sequence_correlate(reference: *const f32, reference_length: u32, other: *const f32, other_length: u32) -> i64 {
    if reference.is_null() || other.is_null() || reference_length == 0 || other_length == 0 {
        return 0;
    }
    spectral::correlate(
        std::slice::from_raw_parts(reference, reference_length as usize),
        std::slice::from_raw_parts(other, other_length as usize),
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    fn sine(frequency: f64, amplitude: f64, rate: f64, seconds: f64, channels: usize) -> Vec<f32> {
        let frames = (rate * seconds) as usize;
        let mut samples = Vec::with_capacity(frames * channels);
        for frame in 0..frames {
            let value = (amplitude * (2.0 * PI * frequency * frame as f64 / rate).sin()) as f32;
            for _ in 0..channels {
                samples.push(value);
            }
        }
        samples
    }

    fn crossings(samples: &[f32], channels: usize) -> usize {
        samples.chunks(channels).collect::<Vec<_>>().windows(2).filter(|pair| (pair[0][0] < 0.0) != (pair[1][0] < 0.0)).count()
    }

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

    #[test]
    fn loudness_of_a_quiet_tone_matches_the_standard() {
        let mut meter = Loudness::new(48000.0, 2);
        meter.add(&sine(997.0, 0.1, 48000.0, 5.0, 2));
        assert!((meter.integrated() - -20.0).abs() < 0.2, "got {}", meter.integrated());
    }

    #[test]
    fn stretching_keeps_the_pitch() {
        let source = sine(440.0, 0.5, 48000.0, 4.0, 2);
        let mut stretcher = Stretcher::new(2);
        stretcher.reset(24000.0);
        let mut output = vec![0f32; 48000 * 2];
        stretcher.render(&source, source.len() / 2, 0.5, &mut output);
        let found = crossings(&output, 2) as f64 / 2.0;
        assert!((found - 440.0).abs() < 8.0, "got {found} cycles");
    }

    #[test]
    fn stretching_holds_the_level() {
        for frequency in [50.0, 60.0, 80.0, 440.0, 3000.0] {
            let mut source = sine(frequency, 0.5, 48000.0, 6.0, 2);
            source.iter_mut().skip(1).step_by(2).for_each(|value| *value = -*value);
            for rate in [0.5, 0.9, 1.25, 2.0, 3.0] {
                let mut stretcher = Stretcher::new(2);
                stretcher.reset(0.0);
                let mut output = vec![0f32; 48000 * 3];
                stretcher.render(&source, source.len() / 2, rate, &mut output);
                for part in output[9600..].chunks_exact(4800) {
                    let level = (part.iter().map(|value| (*value as f64).powi(2)).sum::<f64>() / part.len() as f64).sqrt() / 0.125f64.sqrt();
                    assert!((level - 1.0).abs() < 0.1, "{frequency} Hz at {rate}x plays at {level:.2} of its level");
                }
            }
        }
    }

    #[test]
    fn noise_reduction_quietens_hiss() {
        let mut seed = 12345u64;
        let mut noise = || {
            seed = seed.wrapping_mul(6364136223846793005).wrapping_add(1442695040888963407);
            ((seed >> 33) as f64 / (1u64 << 31) as f64 - 1.0) * 0.05
        };
        let mut samples: Vec<f32> = (0..96000).map(|_| noise() as f32).collect();
        let before: f64 = samples[48000..].iter().map(|value| (*value as f64).powi(2)).sum();
        let mut chain = Chain { rate: 48000.0, channels: 1, states: Vec::new() };
        let slot = Slot { kind: 10, values: [24.0, 6.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0] };
        for block in samples.chunks_mut(512) {
            chain.process(block, &[slot]);
        }
        let after: f64 = samples[48000..].iter().map(|value| (*value as f64).powi(2)).sum();
        assert!(after < before * 0.1, "hiss went from {before} to {after}");
    }

    #[test]
    fn noise_reduction_keeps_speech() {
        let mut seed = 99u64;
        let tone: Vec<f32> = sine(1000.0, 0.3, 48000.0, 2.0, 1).iter().enumerate().map(|(index, value)| if index % 16800 < 9600 { *value } else { 0.0 }).collect();
        let mut samples: Vec<f32> = tone
            .iter()
            .map(|value| {
                seed = seed.wrapping_mul(6364136223846793005).wrapping_add(1442695040888963407);
                *value + (((seed >> 33) as f64 / (1u64 << 31) as f64 - 1.0) * 0.03) as f32
            })
            .collect();
        let mut chain = Chain { rate: 48000.0, channels: 1, states: Vec::new() };
        let slot = Slot { kind: 10, values: [18.0, 6.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0] };
        for block in samples.chunks_mut(512) {
            chain.process(block, &[slot]);
        }
        let delay = Denoiser::LATENCY;
        let matched: f64 = (48000..90000).map(|index| samples[index] as f64 * tone[index - delay] as f64).sum::<f64>();
        let expected: f64 = (48000..90000).map(|index| (tone[index - delay] as f64).powi(2)).sum::<f64>();
        assert!(matched / expected > 0.8, "kept {:.2} of the speech", matched / expected);
    }

    #[test]
    fn correlation_finds_the_offset() {
        let mut seed = 7u64;
        let signal: Vec<f32> = (0..8000)
            .map(|_| {
                seed = seed.wrapping_mul(6364136223846793005).wrapping_add(1442695040888963407);
                ((seed >> 33) as f64 / (1u64 << 31) as f64 - 1.0) as f32
            })
            .collect();
        let later = &signal[1234..];
        assert_eq!(spectral::correlate(&signal, later), 1234);
        let earlier: Vec<f32> = std::iter::repeat(0.0).take(321).chain(signal.iter().copied()).collect();
        assert_eq!(spectral::correlate(&signal, &earlier), -321);
    }

    #[test]
    fn limiter_holds_the_ceiling() {
        let mut samples = sine(200.0, 1.5, 48000.0, 1.0, 2);
        let mut chain = Chain { rate: 48000.0, channels: 2, states: Vec::new() };
        let mut slot = Slot { kind: 6, values: [0.0; 16] };
        slot.values[0] = -1.0;
        for block in samples.chunks_mut(1024) {
            chain.process(block, &[slot]);
        }
        let peak = samples.iter().fold(0f32, |most, value| most.max(value.abs()));
        assert!(peak <= dsp::gain(-1.0) as f32 + 1e-4, "peak {peak}");
    }
}
