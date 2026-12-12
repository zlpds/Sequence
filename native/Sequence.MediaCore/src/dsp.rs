use std::f64::consts::PI;

pub const CHANNELS: usize = 8;

#[derive(Clone, Copy, Default)]
pub struct Biquad {
    b0: f64,
    b1: f64,
    b2: f64,
    a1: f64,
    a2: f64,
    z1: [f64; CHANNELS],
    z2: [f64; CHANNELS],
}

#[derive(Clone, Copy, PartialEq)]
pub enum Shape {
    Peaking,
    LowShelf,
    HighShelf,
    HighPass,
    LowPass,
    BandPass,
}

impl Biquad {
    pub fn set(&mut self, shape: Shape, rate: f64, frequency: f64, q: f64, gain_db: f64) {
        let frequency = frequency.clamp(10.0, rate * 0.49);
        let w = 2.0 * PI * frequency / rate;
        let (sin, cos) = w.sin_cos();
        let alpha = sin / (2.0 * q.max(0.05));
        let a = 10f64.powf(gain_db / 40.0);
        let (b0, b1, b2, a0, a1, a2) = match shape {
            Shape::Peaking => (1.0 + alpha * a, -2.0 * cos, 1.0 - alpha * a, 1.0 + alpha / a, -2.0 * cos, 1.0 - alpha / a),
            Shape::LowShelf => {
                let root = 2.0 * a.sqrt() * alpha;
                (
                    a * ((a + 1.0) - (a - 1.0) * cos + root),
                    2.0 * a * ((a - 1.0) - (a + 1.0) * cos),
                    a * ((a + 1.0) - (a - 1.0) * cos - root),
                    (a + 1.0) + (a - 1.0) * cos + root,
                    -2.0 * ((a - 1.0) + (a + 1.0) * cos),
                    (a + 1.0) + (a - 1.0) * cos - root,
                )
            }
            Shape::HighShelf => {
                let root = 2.0 * a.sqrt() * alpha;
                (
                    a * ((a + 1.0) + (a - 1.0) * cos + root),
                    -2.0 * a * ((a - 1.0) + (a + 1.0) * cos),
                    a * ((a + 1.0) + (a - 1.0) * cos - root),
                    (a + 1.0) - (a - 1.0) * cos + root,
                    2.0 * ((a - 1.0) - (a + 1.0) * cos),
                    (a + 1.0) - (a - 1.0) * cos - root,
                )
            }
            Shape::HighPass => ((1.0 + cos) / 2.0, -(1.0 + cos), (1.0 + cos) / 2.0, 1.0 + alpha, -2.0 * cos, 1.0 - alpha),
            Shape::LowPass => ((1.0 - cos) / 2.0, 1.0 - cos, (1.0 - cos) / 2.0, 1.0 + alpha, -2.0 * cos, 1.0 - alpha),
            Shape::BandPass => (alpha, 0.0, -alpha, 1.0 + alpha, -2.0 * cos, 1.0 - alpha),
        };
        self.b0 = b0 / a0;
        self.b1 = b1 / a0;
        self.b2 = b2 / a0;
        self.a1 = a1 / a0;
        self.a2 = a2 / a0;
    }

    #[inline]
    pub fn run(&mut self, x: f64, channel: usize) -> f64 {
        let y = self.b0 * x + self.z1[channel];
        self.z1[channel] = self.b1 * x - self.a1 * y + self.z2[channel];
        self.z2[channel] = self.b2 * x - self.a2 * y;
        y
    }
}

pub fn decibels(gain: f64) -> f64 {
    if gain <= 1e-9 {
        -180.0
    } else {
        20.0 * gain.log10()
    }
}

pub fn gain(decibels: f64) -> f64 {
    10f64.powf(decibels / 20.0)
}

fn coefficient(rate: f64, milliseconds: f64) -> f64 {
    (-1.0 / (rate * milliseconds.max(0.01) / 1000.0)).exp()
}

#[derive(Default)]
pub struct Dynamics {
    envelope: f64,
    reduction: f64,
}

impl Dynamics {
    pub fn gate(&mut self, samples: &mut [f32], channels: usize, rate: f64, threshold_db: f64) {
        let attack = coefficient(rate, 10.0);
        let release = coefficient(rate, 120.0);
        let threshold = gain(threshold_db);
        for frame in samples.chunks_mut(channels) {
            let peak = frame.iter().fold(0f64, |most, value| most.max((*value as f64).abs()));
            let pull = if peak > self.envelope { attack } else { release };
            self.envelope = pull * self.envelope + (1.0 - pull) * peak;
            let target = if self.envelope >= threshold { 1.0 } else { (self.envelope / threshold).powf(7.0) };
            self.reduction = 0.995 * self.reduction + 0.005 * target;
            for value in frame.iter_mut() {
                *value = (*value as f64 * self.reduction) as f32;
            }
        }
    }

    pub fn compress(&mut self, samples: &mut [f32], channels: usize, rate: f64, threshold_db: f64, ratio: f64, attack_ms: f64, release_ms: f64, makeup_db: f64) {
        let attack = coefficient(rate, attack_ms);
        let release = coefficient(rate, release_ms);
        let ratio = ratio.max(1.0);
        for frame in samples.chunks_mut(channels) {
            let peak = frame.iter().fold(0f64, |most, value| most.max((*value as f64).abs()));
            let over = (decibels(peak) - threshold_db).max(0.0);
            let wanted = over * (1.0 - 1.0 / ratio);
            let pull = if wanted > self.reduction { attack } else { release };
            self.reduction = pull * self.reduction + (1.0 - pull) * wanted;
            let factor = gain(makeup_db - self.reduction);
            for value in frame.iter_mut() {
                *value = (*value as f64 * factor) as f32;
            }
        }
    }
}

pub struct Limiter {
    delay: Vec<f32>,
    needs: Vec<f64>,
    cursor: usize,
    gain: f64,
}

impl Limiter {
    pub fn new(rate: f64, channels: usize) -> Self {
        let length = (rate * 0.005).ceil() as usize + 1;
        Limiter { delay: vec![0.0; length * channels], needs: vec![1.0; length], cursor: 0, gain: 1.0 }
    }

    pub fn process(&mut self, samples: &mut [f32], channels: usize, rate: f64, ceiling_db: f64) {
        let ceiling = gain(ceiling_db);
        let release = coefficient(rate, 50.0);
        let length = self.needs.len();
        for frame in samples.chunks_mut(channels) {
            let peak = frame.iter().fold(0f64, |most, value| most.max((*value as f64).abs()));
            self.needs[self.cursor] = if peak > ceiling { ceiling / peak } else { 1.0 };
            let lowest = self.needs.iter().fold(1f64, |least, value| least.min(*value));
            self.gain = if lowest < self.gain { lowest } else { release * self.gain + (1.0 - release) * lowest };
            for (channel, value) in frame.iter_mut().enumerate() {
                let slot = self.cursor * channels + channel;
                let delayed = self.delay[slot];
                self.delay[slot] = *value;
                *value = (delayed as f64 * self.gain) as f32;
            }

            self.cursor = (self.cursor + 1) % length;
        }
    }
}

pub struct Room {
    combs: Vec<(Vec<f64>, usize, f64)>,
    passes: Vec<(Vec<f64>, usize)>,
}

impl Room {
    pub fn new(rate: f64, channels: usize) -> Self {
        let scale = rate / 44100.0;
        let mut combs = Vec::new();
        let mut passes = Vec::new();
        for channel in 0..channels {
            let spread = channel * 23;
            for length in [1116, 1188, 1277, 1356] {
                combs.push((vec![0.0; ((length + spread) as f64 * scale) as usize + 1], 0, 0.0));
            }
            for length in [556, 441] {
                passes.push((vec![0.0; ((length + spread) as f64 * scale) as usize + 1], 0));
            }
        }
        Room { combs, passes }
    }

    pub fn process(&mut self, samples: &mut [f32], channels: usize, amount: f64) {
        let amount = amount.clamp(0.0, 1.0);
        if amount <= 0.0 {
            return;
        }

        let feedback = 0.7 + 0.25 * amount;
        let damping = 0.3;
        for frame in samples.chunks_mut(channels) {
            for (channel, value) in frame.iter_mut().enumerate() {
                let input = *value as f64 * 0.15;
                let mut wet = 0.0;
                for comb in self.combs[channel * 4..channel * 4 + 4].iter_mut() {
                    let (buffer, cursor, store) = comb;
                    let output = buffer[*cursor];
                    *store = output * (1.0 - damping) + *store * damping;
                    buffer[*cursor] = input + *store * feedback;
                    *cursor = (*cursor + 1) % buffer.len();
                    wet += output;
                }
                for pass in self.passes[channel * 2..channel * 2 + 2].iter_mut() {
                    let (buffer, cursor) = pass;
                    let stored = buffer[*cursor];
                    let output = -wet + stored;
                    buffer[*cursor] = wet + stored * 0.5;
                    *cursor = (*cursor + 1) % buffer.len();
                    wet = output;
                }
                *value = (*value as f64 * (1.0 - amount * 0.3) + wet * amount * 0.5) as f32;
            }
        }
    }
}

pub struct DeEsser {
    detector: Biquad,
    shelf: Biquad,
    envelope: f64,
}

impl DeEsser {
    pub fn new() -> Self {
        DeEsser { detector: Biquad::default(), shelf: Biquad::default(), envelope: 0.0 }
    }

    pub fn process(&mut self, samples: &mut [f32], channels: usize, rate: f64, frequency: f64, threshold_db: f64, most_db: f64) {
        self.detector.set(Shape::BandPass, rate, frequency, 2.0, 0.0);
        let release = coefficient(rate, 60.0);
        let attack = coefficient(rate, 2.0);
        for block in samples.chunks_mut(channels * 32) {
            let mut peak = 0f64;
            for frame in block.chunks(channels) {
                let mixed = frame.iter().map(|value| *value as f64).sum::<f64>() / channels as f64;
                peak = peak.max(self.detector.run(mixed, 0).abs());
            }
            let pull = if peak > self.envelope { attack } else { release };
            self.envelope = pull * self.envelope + (1.0 - pull) * peak;
            let cut = ((decibels(self.envelope) - threshold_db) * 0.8).clamp(0.0, most_db.max(0.0));
            self.shelf.set(Shape::HighShelf, rate, frequency * 0.8, 0.7, -cut);
            for frame in block.chunks_mut(channels) {
                for (channel, value) in frame.iter_mut().enumerate() {
                    *value = self.shelf.run(*value as f64, channel) as f32;
                }
            }
        }
    }
}
