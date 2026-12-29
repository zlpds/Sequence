use std::f64::consts::PI;

pub fn fft(real: &mut [f64], imaginary: &mut [f64], inverse: bool) {
    let size = real.len();
    let mut swap = 0;
    for index in 1..size {
        let mut bit = size >> 1;
        while swap & bit != 0 {
            swap ^= bit;
            bit >>= 1;
        }
        swap |= bit;
        if index < swap {
            real.swap(index, swap);
            imaginary.swap(index, swap);
        }
    }

    let mut length = 2;
    while length <= size {
        let angle = 2.0 * PI / length as f64 * if inverse { 1.0 } else { -1.0 };
        let (step_sin, step_cos) = angle.sin_cos();
        for start in (0..size).step_by(length) {
            let (mut twiddle_real, mut twiddle_imaginary) = (1.0, 0.0);
            for offset in 0..length / 2 {
                let even = start + offset;
                let odd = even + length / 2;
                let odd_real = real[odd] * twiddle_real - imaginary[odd] * twiddle_imaginary;
                let odd_imaginary = real[odd] * twiddle_imaginary + imaginary[odd] * twiddle_real;
                real[odd] = real[even] - odd_real;
                imaginary[odd] = imaginary[even] - odd_imaginary;
                real[even] += odd_real;
                imaginary[even] += odd_imaginary;
                let next = twiddle_real * step_cos - twiddle_imaginary * step_sin;
                twiddle_imaginary = twiddle_real * step_sin + twiddle_imaginary * step_cos;
                twiddle_real = next;
            }
        }
        length <<= 1;
    }

    if inverse {
        for index in 0..size {
            real[index] /= size as f64;
            imaginary[index] /= size as f64;
        }
    }
}

pub fn correlate(reference: &[f32], other: &[f32]) -> i64 {
    let size = (reference.len() + other.len()).next_power_of_two();
    let mut first_real: Vec<f64> = reference.iter().map(|value| *value as f64).chain(std::iter::repeat(0.0)).take(size).collect();
    let mut first_imaginary = vec![0.0; size];
    let mut second_real: Vec<f64> = other.iter().map(|value| *value as f64).chain(std::iter::repeat(0.0)).take(size).collect();
    let mut second_imaginary = vec![0.0; size];
    fft(&mut first_real, &mut first_imaginary, false);
    fft(&mut second_real, &mut second_imaginary, false);
    for index in 0..size {
        let real = first_real[index] * second_real[index] + first_imaginary[index] * second_imaginary[index];
        let imaginary = first_imaginary[index] * second_real[index] - first_real[index] * second_imaginary[index];
        first_real[index] = real;
        first_imaginary[index] = imaginary;
    }
    fft(&mut first_real, &mut first_imaginary, true);
    let (mut best, mut score) = (0i64, f64::MIN);
    for (index, value) in first_real.iter().enumerate() {
        if *value > score {
            score = *value;
            best = if index < size / 2 { index as i64 } else { index as i64 - size as i64 };
        }
    }
    best
}

pub fn hann(size: usize) -> Vec<f64> {
    (0..size).map(|index| 0.5 - 0.5 * (2.0 * PI * index as f64 / size as f64).cos()).collect()
}

pub fn spectrum(samples: &[f32], output: &mut [f32]) {
    let size = samples.len();
    let window = hann(size);
    let mut real: Vec<f64> = samples.iter().zip(&window).map(|(value, weight)| *value as f64 * weight).collect();
    let mut imaginary = vec![0.0; size];
    fft(&mut real, &mut imaginary, false);
    for (bin, slot) in output.iter_mut().enumerate().take(size / 2) {
        let magnitude = (real[bin] * real[bin] + imaginary[bin] * imaginary[bin]).sqrt() * 4.0 / size as f64;
        *slot = (20.0 * magnitude.max(1e-9).log10()) as f32;
    }
}

const FRAME: usize = 1024;
const HOP: usize = 256;
const RISE: f64 = 0.001;
const FALL: f64 = 0.05;
const QUANTILE: f64 = 2.0;

pub struct Denoiser {
    channels: usize,
    window: Vec<f64>,
    input: Vec<Vec<f64>>,
    output: Vec<Vec<f64>>,
    filled: usize,
    noise: Vec<f64>,
    smoothed: Vec<f64>,
    gains: Vec<f64>,
    frames: usize,
}

impl Denoiser {
    pub fn new(channels: usize) -> Self {
        let window: Vec<f64> = hann(FRAME).iter().map(|value| value.sqrt()).collect();
        Denoiser {
            channels,
            window,
            input: vec![vec![0.0; FRAME]; channels],
            output: vec![vec![0.0; FRAME]; channels],
            filled: 0,
            noise: vec![f64::MAX; FRAME / 2 + 1],
            smoothed: vec![0.0; FRAME / 2 + 1],
            gains: vec![1.0; FRAME / 2 + 1],
            frames: 0,
        }
    }

    pub const LATENCY: usize = FRAME;


    pub fn process(&mut self, samples: &mut [f32], reduction_db: f64, sensitivity_db: f64) {
        let floor = 10f64.powf(-reduction_db.max(0.0) / 20.0);
        let margin = 10f64.powf(sensitivity_db / 10.0);
        let channels = self.channels;
        for frame in samples.chunks_mut(channels) {
            for (channel, value) in frame.iter_mut().enumerate() {
                let position = FRAME - HOP + self.filled;
                self.input[channel][position] = *value as f64;
                *value = self.output[channel][self.filled] as f32;
            }

            self.filled += 1;
            if self.filled == HOP {
                self.filled = 0;
                self.transform(floor, margin);
            }
        }
    }

    fn transform(&mut self, floor: f64, margin: f64) {
        let bins = FRAME / 2 + 1;
        let mut spectra = Vec::with_capacity(self.channels);
        let mut power = vec![0.0; bins];
        for channel in 0..self.channels {
            let mut real: Vec<f64> = self.input[channel].iter().zip(&self.window).map(|(value, weight)| value * weight).collect();
            let mut imaginary = vec![0.0; FRAME];
            fft(&mut real, &mut imaginary, false);
            for bin in 0..bins {
                power[bin] += real[bin] * real[bin] + imaginary[bin] * imaginary[bin];
            }
            spectra.push((real, imaginary));
        }

        let silent = power.iter().sum::<f64>() < 1e-12;
        if !silent {
            self.frames += 1;
        }

        for bin in 0..bins {
            if !silent {
                self.smoothed[bin] = if self.frames == 1 { power[bin] } else { 0.7 * self.smoothed[bin] + 0.3 * power[bin] };
                if self.noise[bin] == f64::MAX {
                    self.noise[bin] = self.smoothed[bin].max(1e-20);
                } else {
                    let gap = self.smoothed[bin] - self.noise[bin];
                    self.noise[bin] = (self.noise[bin] + gap * if gap > 0.0 { RISE } else { FALL }).max(1e-20);
                }
            }

            let target = if self.smoothed[bin] > self.noise[bin] * margin * QUANTILE { 1.0 } else { floor };
            let pull = if target > self.gains[bin] { 0.5 } else { 0.15 };
            self.gains[bin] += (target - self.gains[bin]) * pull;
        }

        let gains: Vec<f64> = (0..bins)
            .map(|bin| {
                let left = self.gains[bin.saturating_sub(1)];
                let right = self.gains[(bin + 1).min(bins - 1)];
                (left + 2.0 * self.gains[bin] + right) / 4.0
            })
            .collect();
        for (channel, (mut real, mut imaginary)) in spectra.into_iter().enumerate() {
            for bin in 0..FRAME {
                let mirror = if bin < bins { bin } else { FRAME - bin };
                real[bin] *= gains[mirror];
                imaginary[bin] *= gains[mirror];
            }
            fft(&mut real, &mut imaginary, true);
            let output = &mut self.output[channel];
            output.copy_within(HOP.., 0);
            for value in output[FRAME - HOP..].iter_mut() {
                *value = 0.0;
            }
            for index in 0..FRAME {
                output[index] += real[index] * self.window[index] * (HOP as f64 * 2.0 / FRAME as f64);
            }
            self.input[channel].copy_within(HOP.., 0);
        }
    }
}

pub struct Loudness {
    channels: usize,
    rate: f64,
    shelf: [f64; 5],
    pass: [f64; 5],
    state: Vec<[f64; 4]>,
    energy: Vec<f64>,
    blocks: Vec<f64>,
    current: f64,
    counted: usize,
    step: usize,
    peak: f64,
}

impl Loudness {
    pub fn new(rate: f64, channels: usize) -> Self {
        let shelf = {
            let f0 = 1681.974450955533;
            let g = 3.999843853973347;
            let q = 0.7071752369554196;
            let k = (std::f64::consts::PI * f0 / rate).tan();
            let vh = 10f64.powf(g / 20.0);
            let vb = vh.powf(0.4996667741545416);
            let a0 = 1.0 + k / q + k * k;
            [(vh + vb * k / q + k * k) / a0, 2.0 * (k * k - vh) / a0, (vh - vb * k / q + k * k) / a0, 2.0 * (k * k - 1.0) / a0, (1.0 - k / q + k * k) / a0]
        };
        let pass = {
            let f0 = 38.13547087602444;
            let q = 0.5003270373238773;
            let k = (std::f64::consts::PI * f0 / rate).tan();
            let a0 = 1.0 + k / q + k * k;
            [1.0, -2.0, 1.0, 2.0 * (k * k - 1.0) / a0, (1.0 - k / q + k * k) / a0]
        };
        Loudness {
            channels,
            rate,
            shelf,
            pass,
            state: vec![[0.0; 4]; channels],
            energy: Vec::new(),
            blocks: Vec::new(),
            current: 0.0,
            counted: 0,
            step: (rate * 0.1).round() as usize,
            peak: 0.0,
        }
    }

    pub fn add(&mut self, samples: &[f32]) {
        for frame in samples.chunks(self.channels) {
            let mut sum = 0.0;
            for (channel, value) in frame.iter().enumerate() {
                let x = *value as f64;
                self.peak = self.peak.max(x.abs());
                let state = &mut self.state[channel];
                let shelved = self.shelf[0] * x + state[0];
                state[0] = self.shelf[1] * x - self.shelf[3] * shelved + state[1];
                state[1] = self.shelf[2] * x - self.shelf[4] * shelved;
                let weighted = self.pass[0] * shelved + state[2];
                state[2] = self.pass[1] * shelved - self.pass[3] * weighted + state[3];
                state[3] = self.pass[2] * shelved - self.pass[4] * weighted;
                let weight = if self.channels > 4 && channel == 3 { 0.0 } else if self.channels > 4 && channel >= 4 { 1.41 } else { 1.0 };
                sum += weighted * weighted * weight;
            }

            self.current += sum;
            self.counted += 1;
            if self.counted == self.step {
                self.energy.push(self.current / self.step as f64);
                self.current = 0.0;
                self.counted = 0;
                if self.energy.len() >= 4 {
                    let block = self.energy[self.energy.len() - 4..].iter().sum::<f64>() / 4.0;
                    self.blocks.push(block);
                }
            }
        }
    }

    fn lufs(energy: f64) -> f64 {
        if energy <= 0.0 {
            -144.0
        } else {
            -0.691 + 10.0 * energy.log10()
        }
    }

    pub fn momentary(&self) -> f64 {
        self.blocks.last().map(|block| Self::lufs(*block)).unwrap_or(-144.0)
    }

    pub fn short_term(&self) -> f64 {
        if self.energy.len() < 30 {
            return self.momentary();
        }
        Self::lufs(self.energy[self.energy.len() - 30..].iter().sum::<f64>() / 30.0)
    }

    pub fn integrated(&self) -> f64 {
        let loud: Vec<f64> = self.blocks.iter().copied().filter(|block| Self::lufs(*block) > -70.0).collect();
        if loud.is_empty() {
            return -144.0;
        }
        let gate = Self::lufs(loud.iter().sum::<f64>() / loud.len() as f64) - 10.0;
        let kept: Vec<f64> = loud.into_iter().filter(|block| Self::lufs(*block) > gate).collect();
        if kept.is_empty() {
            return -144.0;
        }
        Self::lufs(kept.iter().sum::<f64>() / kept.len() as f64)
    }

    pub fn peak(&self) -> f64 {
        if self.peak <= 0.0 {
            -144.0
        } else {
            20.0 * self.peak.log10()
        }
    }

    pub fn rate(&self) -> f64 {
        self.rate
    }
}

const STRETCH_FRAME: usize = 2048;
const STRETCH_HOP: usize = 1024;
const SEARCH: i64 = 768;
const COARSE: usize = 8;

pub struct Stretcher {
    channels: usize,
    window: Vec<f64>,
    accumulator: Vec<f64>,
    ready: std::collections::VecDeque<f32>,
    position: f64,
    previous: f64,
    started: bool,
    skip: usize,
}

impl Stretcher {
    pub fn new(channels: usize) -> Self {
        Stretcher {
            channels,
            window: hann(STRETCH_FRAME),
            accumulator: vec![0.0; STRETCH_FRAME * channels],
            ready: std::collections::VecDeque::new(),
            position: 0.0,
            previous: 0.0,
            started: false,
            skip: 0,
        }
    }

    pub fn reset(&mut self, position: f64) {
        self.accumulator.iter_mut().for_each(|value| *value = 0.0);
        self.ready.clear();
        self.position = position;
        self.started = false;
        self.skip = Self::LATENCY * self.channels;
    }

    fn sample(source: &[f32], frames: usize, channels: usize, frame: i64, channel: usize) -> f64 {
        if frame < 0 || frame as usize >= frames {
            0.0
        } else {
            source[frame as usize * channels + channel] as f64
        }
    }

    fn reduced(source: &[f32], frames: usize, channels: usize, start: i64, length: usize, step: usize) -> Vec<f64> {
        (0..length * channels)
            .map(|slot| {
                let first = start + (slot / channels * step) as i64;
                (first..first + step as i64).map(|frame| Self::sample(source, frames, channels, frame, slot % channels)).sum()
            })
            .collect()
    }

    fn closest(source: &[f32], frames: usize, channels: usize, natural: i64, center: i64, reach: i64, step: usize) -> i64 {
        let length = (STRETCH_FRAME - STRETCH_HOP) / step;
        let steps = reach as usize / step;
        let target = Self::reduced(source, frames, channels, natural, length, step);
        let region = Self::reduced(source, frames, channels, center - (steps * step) as i64, length + steps * 2, step);
        let score = |shift: usize| {
            let (mut matched, mut energy) = (0.0, 1e-9);
            for (value, wanted) in region[shift * channels..(shift + length) * channels].iter().zip(&target) {
                matched += value * wanted;
                energy += value * value;
            }
            matched / f64::sqrt(energy)
        };
        let (mut best, mut most) = (steps, score(steps));
        for shift in 0..=steps * 2 {
            let value = score(shift);
            if value > most {
                (best, most) = (shift, value);
            }
        }
        center + (best as i64 - steps as i64) * step as i64
    }

    pub fn render(&mut self, source: &[f32], frames: usize, rate: f64, output: &mut [f32]) {
        let channels = self.channels;
        let wanted = output.len();
        if !self.started && self.skip > 0 {
            let middle = (STRETCH_FRAME / 2) as f64;
            self.position -= middle + (Self::LATENCY as f64 - middle) * rate;
        }

        while self.ready.len() < wanted {
            let nominal = self.position.round() as i64;
            let chosen = if !self.started {
                nominal
            } else {
                let natural = self.previous as i64 + STRETCH_HOP as i64;
                let rough = Self::closest(source, frames, channels, natural, nominal, SEARCH, COARSE);
                Self::closest(source, frames, channels, natural, rough, COARSE as i64, 1)
            };

            for index in 0..STRETCH_FRAME {
                for channel in 0..channels {
                    self.accumulator[index * channels + channel] += Self::sample(source, frames, channels, chosen + index as i64, channel) * self.window[index];
                }
            }

            for value in self.accumulator[..STRETCH_HOP * channels].iter() {
                if self.skip > 0 {
                    self.skip -= 1;
                } else {
                    self.ready.push_back(*value as f32);
                }
            }
            self.accumulator.copy_within(STRETCH_HOP * channels.., 0);
            let length = self.accumulator.len();
            self.accumulator[length - STRETCH_HOP * channels..].iter_mut().for_each(|value| *value = 0.0);
            self.previous = chosen as f64;
            self.started = true;
            self.position += STRETCH_HOP as f64 * rate;
        }

        for slot in output.iter_mut() {
            *slot = self.ready.pop_front().unwrap_or(0.0);
        }
    }

    pub const LATENCY: usize = STRETCH_FRAME - STRETCH_HOP;
}
