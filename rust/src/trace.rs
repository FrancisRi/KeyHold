//! The input thread exclusively owns the ring. Only paused commands allocate,
//! copy or clear it. Hook paths store numbers, never text or general key events.
use crate::engine::{Action, Key, Kind};
use std::cell::RefCell;
use std::sync::atomic::{AtomicUsize, Ordering};
use std::time::{Duration, Instant};

pub const LIMIT: usize = 4096;

#[repr(C)]
#[derive(Clone, Copy, Default, Debug)]
pub struct Entry {
    pub serial: u64,
    pub elapsed_us: u64,
    pub sequence: u64,
    pub step: u32,
    pub code: i32,
    pub data: [i32; 4],
}

struct Log {
    records: Box<[Entry]>,
    origin: Instant,
    serial: u64,
    next_sequence: u64,
    active: u64,
    step: u32,
    // Associate late ups with their original macro even after takeover.
    owners: [u64; 256],
}

impl Log {
    fn new() -> Self {
        let log = Self {
            records: vec![Entry::default(); LIMIT].into_boxed_slice(),
            origin: Instant::now(),
            serial: 0,
            next_sequence: 0,
            active: 0,
            step: 0,
            owners: [0; 256],
        };
        LOGGERS.fetch_add(1, Ordering::Relaxed);
        log
    }
    fn write(&mut self, code: i32, data: [i32; 4]) {
        let slot = self.serial as usize % LIMIT;
        self.serial += 1;
        self.records[slot] = Entry {
            serial: self.serial,
            elapsed_us: self.origin.elapsed().as_micros() as u64,
            sequence: self.active,
            step: self.step,
            code,
            data,
        };
    }
    fn snapshot(&self) -> Vec<Entry> {
        (self.serial.saturating_sub(LIMIT as u64)..self.serial)
            .map(|i| self.records[i as usize % LIMIT])
            .collect()
    }
}

// Cheap process-wide negative test avoids emulated TLS lookup on Windows GNU.
// Data and enablement remain private to each worker's own thread.
static LOGGERS: AtomicUsize = AtomicUsize::new(0);
impl Drop for Log {
    fn drop(&mut self) {
        LOGGERS.fetch_sub(1, Ordering::Relaxed);
    }
}
thread_local! {
    static LOG: RefCell<Option<Log>> = const {RefCell::new(None)};
}

// Keep the disabled branch free of clock reads, allocation, and shared locks.
#[inline(always)]
fn logged(f: impl FnOnce(&mut Log)) {
    if LOGGERS.load(Ordering::Relaxed) != 0 {
        LOG.with_borrow_mut(|slot| {
            if let Some(log) = slot {
                f(log);
            }
        });
    }
}

pub fn control(op: i32) -> Option<Vec<Entry>> {
    LOG.with_borrow_mut(|slot| {
        match op {
            0 => {
                *slot = None;
            }
            1 => {
                slot.get_or_insert_with(Log::new);
            }
            2 if slot.is_some() => *slot = Some(Log::new()),
            3 => return Some(slot.as_ref()?.snapshot()),
            _ => return None,
        }
        Some(Vec::new())
    })
}

#[inline]
pub fn event(code: i32, data: [i32; 4]) {
    logged(|log| log.write(code, data));
}

#[inline]
pub fn begin(binding: Key, suppress: bool) {
    logged(|log| {
        log.next_sequence += 1;
        log.active = log.next_sequence;
        log.step = 0;
        log.owners[binding & 255] = log.active;
        log.write(1, [binding as i32, suppress as i32, 0, 0]);
    });
}

#[inline]
pub fn released(key: Key) {
    logged(|log| {
        let owner = std::mem::take(&mut log.owners[key]);
        if owner != 0 {
            let current = log.active;
            let step = log.step;
            if owner != current {
                log.step = 0;
            }
            log.active = owner;
            log.write(2, [key as i32, (owner == current) as i32, 0, 0]);
            log.active = current;
            log.step = step;
        }
    });
}

#[inline]
pub fn finish(reason: i32) {
    logged(|log| {
        if log.active != 0 {
            log.write(3, [reason, 0, 0, 0]);
            log.active = 0;
            log.step = 0;
        }
    });
}

#[inline]
pub fn action(index: usize, a: Action, due: Duration, now: impl FnOnce() -> Duration) {
    logged(|log| {
        let (kind, key) = match a.kind {
            Kind::Tap(k) => (1, k),
            Kind::Click(_) => (2, 0),
            Kind::Move(_) => (3, 0),
            Kind::Hold(_) => (4, 0),
            Kind::Here => (5, 0),
            Kind::Visit(_) => (6, 0),
            Kind::Return => (7, 0),
            Kind::Loop => (8, 0),
            Kind::HandKey(_) => (9, 0),
            Kind::Pulse(k) => (10, k),
            Kind::PulseClick => (11, 0),
            Kind::ReturnOnUp => (12, 0),
            Kind::Position(_) => (13, 0),
        };
        log.step = index as u32 + 1;
        let late = now().saturating_sub(due).as_micros().min(i32::MAX as u128) as i32;
        log.write(5, [kind, key as i32, a.gap as i32, late]);
    });
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn off_by_default_bounded_ordered_and_erasable() {
        assert_eq!(std::mem::size_of::<Entry>(), 48);
        assert!(control(3).is_none());
        control(1).unwrap();
        for i in 0..LIMIT + 17 {
            event(8, [i as i32, 0, 0, 0]);
        }
        let copy = control(3).unwrap();
        assert_eq!(copy.len(), LIMIT);
        assert_eq!(copy[0].serial, 18);
        assert!(copy
            .windows(2)
            .all(|w| w[0].serial + 1 == w[1].serial && w[0].elapsed_us <= w[1].elapsed_us));
        control(2).unwrap();
        assert!(control(3).unwrap().is_empty());
        control(0).unwrap();
        event(8, [1, 2, 3, 4]);
        assert!(control(3).is_none());
    }
}
