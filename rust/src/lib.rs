mod engine;
#[cfg(test)]
mod tests;
mod trace;
#[cfg(windows)]
mod windows;
mod worker;

#[cfg(windows)]
mod abi {
    use super::engine::{Action, Hand, Kind};
    use super::windows::Runtime;
    use super::worker::{Capture, Command, Event, Profile};
    use std::collections::HashMap;
    use std::{ptr, slice};

    #[repr(C)]
    pub struct Binding {
        key: i32,
        first: i32,
        count: i32,
    }

    #[repr(C)]
    #[derive(Clone, Copy)]
    pub struct Step {
        kind: i32,
        key: i32,
        x: i32,
        y: i32,
        duration: i32,
        gap: i32,
        relative: i32,
    }

    // Callers own input buffers only for the duration of the call. The worker
    // receives an owned snapshot and never calls back into managed code.
    unsafe fn input<'a, T>(p: *const T, count: i32, max: i32) -> Option<&'a [T]> {
        if count < 0 || count > max || (count != 0 && p.is_null()) {
            return None;
        }
        Some(if count == 0 {
            &[]
        } else {
            slice::from_raw_parts(p, count as usize)
        })
    }

    fn key(value: i32) -> Option<usize> {
        (1..256).contains(&value).then_some(value as usize)
    }

    fn chord(value: i32) -> Option<usize> {
        ((1..=0x1fff).contains(&value) && !matches!(value & 255, 0 | 1 | 0x75 | 0x77 | 0x7b))
            .then_some(value as usize)
    }

    fn profile(
        bindings: &[Binding],
        steps: &[Step],
        suppress: bool,
        hand: Hand,
    ) -> Option<Profile> {
        let mut result = HashMap::with_capacity(bindings.len());
        for binding in bindings {
            let start = usize::try_from(binding.first).ok()?;
            let count = usize::try_from(binding.count).ok()?;
            if !(1..=21).contains(&count) {
                return None;
            }
            let mut actions = Vec::with_capacity(count);
            for step in steps.get(start..start.checked_add(count)?)? {
                let p = (step.x, step.y);
                let kind = match step.kind {
                    1 => Kind::Tap(key(step.key)?),
                    2 => Kind::Click(p),
                    3 => Kind::Move(p),
                    4 => Kind::Hold(p),
                    5 => Kind::Here,
                    6 => Kind::Visit(p),
                    7 => Kind::Return,
                    8 => Kind::Loop,
                    9 if hand.valid() => Kind::HandKey(hand),
                    10 => Kind::Pulse(key(step.key)?),
                    11 => Kind::PulseClick,
                    12 => Kind::ReturnOnUp,
                    13 => Kind::Position(p),
                    _ => return None,
                };
                if !(1..=60_000).contains(&step.duration) || !(0..=60_000).contains(&step.gap) {
                    return None;
                }
                if !matches!(step.relative, 0 | 1)
                    || (step.relative == 1 && !matches!(step.kind, 2 | 3 | 4 | 6 | 9 | 13))
                {
                    return None;
                }
                actions.push(Action {
                    relative: step.relative == 1,
                    kind,
                    duration: step.duration as u64,
                    gap: step.gap as u64,
                });
            }
            // A loop must yield to the message pump even when all gaps are zero.
            for (i, action) in actions.iter().enumerate() {
                if action.kind == Kind::Loop
                    && (i + 1 != count
                        || !actions[..i].iter().any(|a| {
                            a.gap > 0
                                || matches!(
                                    a.kind,
                                    Kind::Tap(_) | Kind::Here | Kind::Click(_) | Kind::Visit(_)
                                )
                        }))
                {
                    return None;
                }
                if action.kind == Kind::ReturnOnUp
                    && (i + 2 != count || actions[i + 1].kind != Kind::Return)
                {
                    return None;
                }
            }
            let id = chord(binding.key)?;
            if result.keys().any(|&other| {
                (0..16).any(|m| {
                    super::engine::matches_chord(id, id & 255, m)
                        && super::engine::matches_chord(other, id & 255, m)
                })
            }) {
                return None;
            }
            if result.insert(id, actions).is_some() {
                return None;
            }
        }
        Some(Profile {
            bindings: result,
            suppress,
        })
    }

    #[no_mangle]
    pub extern "C" fn kh_abi_version() -> u32 {
        9
    }

    #[no_mangle]
    pub unsafe extern "C" fn kh_create(
        keys: *const i32,
        count: i32,
        error: *mut u32,
    ) -> *mut Runtime {
        let mut supported = [false; 256];
        let Some(keys) = input(keys, count, 255) else {
            return ptr::null_mut();
        };
        for &value in keys {
            let Some(key) = key(value) else {
                return ptr::null_mut();
            };
            supported[key] = true;
        }
        match Runtime::spawn(supported) {
            Ok(runtime) => Box::into_raw(Box::new(runtime)),
            Err(code) => {
                if let Some(error) = error.as_mut() {
                    *error = code;
                }
                ptr::null_mut()
            }
        }
    }

    #[no_mangle]
    pub unsafe extern "C" fn kh_destroy(handle: *mut Runtime) {
        if !handle.is_null() {
            drop(Box::from_raw(handle));
        }
    }

    // Copy through an owned response. No caller pointer outlives this call,
    // including when the UI times out waiting for the message pump.
    #[no_mangle]
    pub unsafe extern "C" fn kh_diagnostics(
        handle: *const Runtime,
        op: i32,
        dest: *mut crate::trace::Entry,
        capacity: i32,
    ) -> i32 {
        use std::{sync::mpsc, time::Duration};
        let Some(h) = handle.as_ref() else {
            return -1;
        };
        if !(0..=3).contains(&op)
            || (op == 3 && (dest.is_null() || capacity < crate::trace::LIMIT as i32))
        {
            return -1;
        }
        let (reply, result) = mpsc::sync_channel(1);
        if !h.post(Command::Diagnostics(op, reply)) {
            return -1;
        }
        match result.recv_timeout(Duration::from_secs(2)) {
            Ok(Some(entries)) => {
                if !entries.is_empty() {
                    if op != 3 || entries.len() > capacity as usize {
                        return -1;
                    }
                    ptr::copy_nonoverlapping(entries.as_ptr(), dest, entries.len());
                }
                entries.len() as i32
            }
            Ok(None) => -2,
            Err(_) => -1,
        }
    }

    #[no_mangle]
    pub unsafe extern "C" fn kh_ticket(handle: *const Runtime) -> i32 {
        handle.as_ref().map_or(0, |h| h.shared.ticket())
    }

    #[no_mangle]
    pub unsafe extern "C" fn kh_request_start(handle: *const Runtime) -> i32 {
        handle.as_ref().map_or(0, |h| h.shared.invalidate())
    }

    #[no_mangle]
    pub unsafe extern "C" fn kh_start(
        handle: *const Runtime,
        target: isize,
        ticket: i32,
        bindings: *const Binding,
        binding_count: i32,
        steps: *const Step,
        step_count: i32,
        suppress: i32,
        automatic: i32,
        hand: *const Hand,
    ) -> i32 {
        let Some(h) = handle.as_ref() else {
            return 0;
        };
        if h.shared.ticket() != ticket {
            return 1;
        }
        let (Some(bindings), Some(steps)) = (
            input(bindings, binding_count, 36),
            input(steps, step_count, 36 * 21),
        ) else {
            return -1;
        };
        let Some(hand) = hand.as_ref() else {
            return -1;
        };
        let Some(profile) = profile(bindings, steps, suppress != 0, *hand) else {
            return -1;
        };
        let command = if automatic != 0 {
            Command::AutoStart(profile, target, ticket)
        } else {
            Command::Start(profile, target, ticket)
        };
        i32::from(h.post(command))
    }

    #[no_mangle]
    pub unsafe extern "C" fn kh_stop(handle: *const Runtime, reason: i32, confirm: i32) {
        if let Some(h) = handle.as_ref() {
            let ticket = h.shared.invalidate();
            h.post(Command::Stop(reason, confirm != 0, ticket));
        }
    }

    #[no_mangle]
    pub unsafe extern "C" fn kh_set_shortcuts(
        handle: *const Runtime,
        stop: i32,
        record: i32,
    ) -> i32 {
        let Some(h) = handle.as_ref() else { return 0 };
        if chord(stop).is_none()
            || stop & 255 < 8
            || (record != 0 && (chord(record).is_none() || record & 255 < 8))
        {
            return 0;
        }
        i32::from(h.post(Command::Shortcuts(stop as usize, record as usize)))
    }

    #[no_mangle]
    pub unsafe extern "C" fn kh_capture_preset(handle: *const Runtime) -> i32 {
        let Some(h) = handle.as_ref() else { return 0 };
        i32::from(h.post(h.shared.request_capture(Capture::Preset)))
    }

    #[no_mangle]
    pub unsafe extern "C" fn kh_record_point(
        handle: *const Runtime,
        request: i32,
        hint: isize,
    ) -> i32 {
        let Some(h) = handle.as_ref() else { return 0 };
        i32::from(h.post(h.shared.request_capture(Capture::Point { request, hint })))
    }

    #[no_mangle]
    pub unsafe extern "C" fn kh_capture_key(handle: *const Runtime, bind_point: i32) -> i32 {
        let Some(h) = handle.as_ref() else {
            return 0;
        };
        i32::from(h.post(h.shared.request_capture(if bind_point != 0 {
            Capture::BindPoint
        } else {
            Capture::Key
        })))
    }

    #[no_mangle]
    pub unsafe extern "C" fn kh_set_notification_window(handle: *const Runtime, window: isize) {
        if let Some(h) = handle.as_ref() {
            h.set_notification_window(window);
        }
    }

    #[no_mangle]
    pub unsafe extern "C" fn kh_poll(handle: *const Runtime, event: *mut Event) -> i32 {
        let (Some(h), Some(event)) = (handle.as_ref(), event.as_mut()) else {
            return 0;
        };
        if let Some(next) = h.shared.poll() {
            *event = next;
            // Verify the sampled window off the hook thread. Never substitute
            // the current window or current geometry for a queued capture.
            if matches!(event.kind, super::worker::POINT | super::worker::RECORDED)
                && (!super::windows::game_window(event.window)
                    || !super::worker::inside_client(event.client, (event.x, event.y)))
            {
                event.kind = super::worker::ERROR;
                event.reason = super::worker::Reason::OutsideGame as i32;
                event.cue = 4;
            }
            1
        } else {
            0
        }
    }

    #[cfg(test)]
    #[test]
    fn bridge_layout_and_snapshot_bounds() {
        use std::mem::size_of;
        assert_eq!(size_of::<Hand>(), 40);
        assert_eq!(
            (size_of::<Event>(), size_of::<Binding>(), size_of::<Step>()),
            (64, 12, 28)
        );
        let steps = [Step {
            kind: 4,
            key: 0,
            relative: 0,
            x: -1920,
            y: 5,
            duration: 40,
            gap: 0,
        }];
        let valid = [Binding {
            key: 69,
            first: 0,
            count: 1,
        }];
        assert!(profile(&valid, &steps, true, Hand::default()).is_some());
        let mut packed = [
            Binding {
                key: 0x1145,
                ..valid[0]
            },
            Binding {
                key: 0x245,
                ..valid[0]
            },
        ];
        assert!(profile(&packed, &steps, true, Hand::default()).is_some());
        packed[0].key = 0x145;
        assert!(profile(&packed, &steps, true, Hand::default()).is_none());
        packed[0].key = 0x175;
        assert!(profile(&packed, &steps, true, Hand::default()).is_none());
        let looping = [Binding {
            key: 69,
            first: 0,
            count: 2,
        }];
        let mut cycle = [
            Step {
                kind: 11,
                ..steps[0]
            },
            Step {
                kind: 8,
                ..steps[0]
            },
        ];
        assert!(profile(&looping, &cycle, true, Hand::default()).is_none());
        cycle[0].gap = 1;
        assert!(profile(&looping, &cycle, true, Hand::default()).is_some());
        cycle[0].kind = 9;
        assert!(profile(&looping, &cycle, true, Hand::default()).is_none());
        let invalid = [Binding {
            key: 69,
            first: 1,
            count: 1,
        }];
        assert!(profile(&invalid, &steps, true, Hand::default()).is_none());
    }
}
