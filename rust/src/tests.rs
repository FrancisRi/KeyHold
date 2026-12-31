use crate::engine::{Action, Engine, Error, Key, Kind, Output, Point, Result};
use crate::worker::{
    Capture, Command, Event, Platform, Profile, Reason, Shared, Worker, ERROR, KEY, POINT, RUNNING,
    START, STOPPED,
};
use std::collections::HashMap;
use std::sync::Arc;
use std::time::Duration;

#[derive(Default)]
struct Fake {
    mouse_hook: bool,
    fail_hook: bool,
    time: Duration,
    cursor: Option<Point>,
    foreground: isize,
    game_pid: Option<u32>,
    bounds: Option<crate::worker::Geometry>,
    locked_bounds: Option<crate::worker::Geometry>,
    locked: Option<(isize, u32)>,
    leave_on_pulse: bool,
    hit: Option<isize>,
    events: Vec<String>,
    fail_press: bool,
    fail_mouse_up: bool,
    fail_key_up: bool,
    physical: Option<Key>,
    release_cost: Duration,
    on_pulse: Option<Box<dyn FnOnce()>>,
}

impl Output for Fake {
    fn now(&self) -> Duration {
        self.time
    }
    fn check_target(&self, point: Option<Point>) -> Result<()> {
        if let Some((hwnd, pid)) = self.locked {
            if hwnd != self.foreground || self.game_pid != Some(pid) {
                return Err(Error::Foreground);
            }
            if self.bounds.is_none() || self.bounds != self.locked_bounds {
                return Err(Error::GeometryChanged);
            }
            if point.is_some_and(|p| self.window_at(p) != hwnd) {
                return Err(Error::OutsideGame);
            }
        }
        Ok(())
    }
    fn input_pending(&self) -> bool {
        #[cfg(windows)]
        return crate::windows::input_pending();
        #[cfg(not(windows))]
        false
    }
    fn is_down(&self, key: Key) -> bool {
        self.physical == Some(key)
    }
    fn cursor(&self) -> Result<Point> {
        Ok(self.cursor.unwrap_or((-100, 75)))
    }
    fn press_here(&mut self) -> Result<()> {
        self.events.push("here".into());
        Ok(())
    }
    fn pulse_key(&mut self, key: Key) -> Result<()> {
        self.press_key(key)?;
        self.release_key(key)?;
        crate::trace::event(22, [key as i32, 2, 2, 0]);
        if self.leave_on_pulse {
            self.foreground = 55;
        }
        if let Some(callback) = self.on_pulse.take() {
            callback();
        }
        Ok(())
    }
    fn pulse_click(&mut self) -> Result<()> {
        self.press_here()?;
        self.release_mouse()
    }
    fn press_at(&mut self, (x, y): Point) -> Result<()> {
        self.cursor = Some((x, y));
        self.events.push(format!("down:{x},{y}"));
        if self.fail_press {
            Err(Error::Mouse(1))
        } else {
            Ok(())
        }
    }
    fn move_to(&mut self, (x, y): Point) -> Result<()> {
        self.cursor = Some((x, y));
        self.events.push(format!("move:{x},{y}"));
        Ok(())
    }
    fn release_mouse(&mut self) -> Result<()> {
        self.events.push("up".into());
        self.time += self.release_cost;
        if self.fail_mouse_up {
            Err(Error::Mouse(2))
        } else {
            Ok(())
        }
    }
    fn press_key(&mut self, key: Key) -> Result<()> {
        self.events.push(format!("key-down:{key}"));
        Ok(())
    }
    fn release_key(&mut self, key: Key) -> Result<()> {
        self.events.push(format!("key-up:{key}"));
        self.time += self.release_cost;
        if self.fail_key_up {
            Err(Error::Keyboard(3))
        } else {
            Ok(())
        }
    }
}

impl Platform for Fake {
    fn set_mouse_hook(&mut self, enabled: bool) -> Result<bool> {
        if self.fail_hook {
            return Err(Error::MouseHook(5));
        }
        Ok(std::mem::replace(&mut self.mouse_hook, enabled) != enabled)
    }
    fn foreground(&self) -> isize {
        self.foreground
    }
    fn locked_geometry(&self) -> Option<crate::worker::Geometry> {
        self.locked_bounds
    }
    fn pid(&self, window: isize) -> u32 {
        if window == 42 {
            self.game_pid.unwrap_or_default()
        } else {
            0
        }
    }
    fn geometry(&self, _: isize) -> Option<crate::worker::Geometry> {
        self.bounds
    }
    fn is_game(&self, hwnd: isize) -> bool {
        hwnd == 42 && self.game_pid.is_some()
    }
    fn lock_game(&mut self, hwnd: isize) -> Result<()> {
        if !self.is_game(hwnd) {
            return Err(Error::Foreground);
        }
        self.locked_bounds = self.bounds;
        self.locked = Some((hwnd, self.game_pid.ok_or(Error::Foreground)?));
        Ok(())
    }
    fn unlock_game(&mut self) {
        self.locked = None;
    }
    fn own_window(&self, window: isize) -> bool {
        window == 99
    }
    fn window_at(&self, _: Point) -> isize {
        self.hit.unwrap_or(self.foreground)
    }
    fn validate_point(&self, point: Point) -> Result<()> {
        if point.0 == 10000 {
            Err(Error::OutsideDisplay(point))
        } else {
            Ok(())
        }
    }
}

fn action(kind: Kind, duration: u64, gap: u64) -> Action {
    Action {
        relative: false,
        kind,
        duration,
        gap,
    }
}
fn hold(x: i32, y: i32) -> Action {
    action(Kind::Hold((x, y)), 40, 0)
}
fn tap() -> Action {
    action(Kind::Tap(49), 40, 10)
}
fn simple() -> HashMap<Key, Vec<Action>> {
    HashMap::from([(69, vec![hold(100, 200)]), (70, vec![hold(-300, 400)])])
}
fn engine(bindings: HashMap<Key, Vec<Action>>) -> (Engine, Fake) {
    let (mut engine, mut out) = (Engine::new(), Fake::default());
    engine.configure(&mut out, bindings, true).unwrap();
    engine.start().unwrap();
    (engine, out)
}
fn advance(engine: &mut Engine, out: &mut Fake, time: u64) {
    out.time = ms(time);
    engine.advance(out).unwrap();
}

fn ms(time: u64) -> Duration {
    Duration::from_millis(time)
}

#[test]
fn continuous_takeover_matches_reference_trace() {
    let (mut engine, mut out) = engine(simple());
    for (key, down) in [(69, true), (70, true), (70, true), (69, false), (70, false)] {
        assert!(engine.key_event(&mut out, key, down).unwrap());
    }
    assert_eq!(out.events, ["down:100,200", "move:-300,400", "up"]);
}

#[test]
fn no_fallback_and_intercept_pairs_survive_reconfiguration() {
    let (mut engine, mut out) = engine(simple());
    for (key, down) in [(69, true), (70, true), (70, false), (69, true)] {
        assert!(engine.key_event(&mut out, key, down).unwrap());
    }
    assert_eq!(out.events, ["down:100,200", "move:-300,400", "up"]);
    engine.configure(&mut out, simple(), false).unwrap();
    assert!(engine.key_event(&mut out, 69, false).unwrap());
    engine.start().unwrap();
    assert!(!engine.key_event(&mut out, 69, true).unwrap());
    assert_eq!(out.events.last().unwrap(), "down:100,200");
}

#[test]
fn short_tap_completes_prefix_main_click_and_postfix() {
    let (mut engine, mut out) = engine(HashMap::from([(
        88,
        vec![
            tap(),
            action(Kind::Hold((500, 400)), 40, 10),
            action(Kind::Move((800, 400)), 40, 0),
        ],
    )]));
    engine.key_event(&mut out, 88, true).unwrap();
    engine.key_event(&mut out, 88, false).unwrap();
    for time in [39, 40, 49, 50, 89, 90, 99, 100] {
        advance(&mut engine, &mut out, time);
    }
    assert_eq!(
        out.events,
        [
            "key-down:49",
            "key-up:49",
            "down:500,400",
            "up",
            "move:800,400"
        ]
    );
    assert_eq!(engine.active_key, None);
    assert!(!engine.needs_release());
}

#[test]
fn an_existing_hold_releases_before_delayed_postfix() {
    let (mut engine, mut out) = engine(HashMap::from([(
        88,
        vec![action(Kind::Hold((500, 400)), 40, 40), tap()],
    )]));
    engine.key_event(&mut out, 88, true).unwrap();
    engine.key_event(&mut out, 88, false).unwrap();
    assert_eq!(out.events, ["down:500,400", "up"]);
    for time in [40, 80, 90] {
        advance(&mut engine, &mut out, time);
    }
    assert_eq!(
        out.events,
        ["down:500,400", "up", "key-down:49", "key-up:49"]
    );
}

#[test]
fn only_persistent_hold_is_inherited() {
    let (mut engine, mut out) = engine(HashMap::from([
        (69, vec![hold(100, 200)]),
        (70, vec![tap(), hold(-300, 400)]),
        (88, vec![action(Kind::Click((500, 400)), 40, 0)]),
    ]));
    for key in [69, 70, 88] {
        engine.key_event(&mut out, key, true).unwrap();
    }
    assert_eq!(
        out.events,
        [
            "down:100,200",
            "key-down:49",
            "key-up:49",
            "up",
            "down:500,400"
        ]
    );
    engine.key_event(&mut out, 88, false).unwrap();
    engine.key_event(&mut out, 69, false).unwrap();
    engine.key_event(&mut out, 69, true).unwrap();
    assert_eq!(out.events[5..], ["up", "down:100,200"]);
}

#[test]
fn repressed_trigger_replaces_pending_short_tap() {
    let (mut engine, mut out) = engine(HashMap::from([(88, vec![tap(), hold(500, 400)])]));
    for down in [true, false, true] {
        engine.key_event(&mut out, 88, down).unwrap();
    }
    advance(&mut engine, &mut out, 40);
    advance(&mut engine, &mut out, 50);
    engine.key_event(&mut out, 88, false).unwrap();
    assert_eq!(
        out.events,
        [
            "key-down:49",
            "key-up:49",
            "key-down:49",
            "key-up:49",
            "down:500,400",
            "up"
        ]
    );
}

#[test]
fn gap_starts_after_actual_release() {
    let (mut engine, mut out) = engine(HashMap::from([(88, vec![tap(), hold(500, 400)])]));
    engine.key_event(&mut out, 88, true).unwrap();
    out.release_cost = Duration::from_micros(7750);
    advance(&mut engine, &mut out, 54);
    let deadline = Duration::from_micros(71_750);
    assert_eq!(engine.deadline(), Some(deadline));
    out.time = deadline - Duration::from_nanos(100);
    engine.advance(&mut out).unwrap();
    assert_eq!(out.events, ["key-down:49", "key-up:49"]);
    out.time = deadline;
    engine.advance(&mut out).unwrap();
    assert_eq!(out.events.last().unwrap(), "down:500,400");
}

#[test]
fn release_latches_and_physical_keys_survive_failures() {
    let (mut engine, mut out) = engine(HashMap::from([(69, vec![hold(100, 200), tap()])]));
    engine.key_event(&mut out, 69, true).unwrap();
    out.fail_key_up = true;
    out.fail_mouse_up = true;
    assert_eq!(engine.stop(&mut out), Err(Error::Keyboard(3)));
    assert_eq!(
        out.events,
        ["down:100,200", "key-down:49", "key-up:49", "up"]
    );
    assert_eq!(engine.start(), Err(Error::NeedsRelease));
    assert!(engine.key_event(&mut out, 69, false).unwrap());
    out.fail_key_up = false;
    out.fail_mouse_up = false;
    engine.stop(&mut out).unwrap();
    assert!(!engine.needs_release());
    assert_eq!(out.events[4..], ["key-up:49", "up"]);
    engine.start().unwrap();
    out.fail_press = true;
    assert_eq!(engine.key_event(&mut out, 69, true), Err(Error::Mouse(1)));
    assert!(!engine.enabled);
    assert_eq!(out.events[6..], ["down:100,200", "up"]);
    assert!(engine.swallowed(69));
}

#[test]
fn physically_held_tap_key_preserves_timing_and_continues() {
    let (mut engine, mut out) = engine(HashMap::from([(88, vec![tap(), hold(500, 400)])]));
    out.physical = Some(49);
    assert!(engine.key_event(&mut out, 88, true).unwrap());
    advance(&mut engine, &mut out, 40);
    advance(&mut engine, &mut out, 49);
    assert!(out.events.is_empty());
    advance(&mut engine, &mut out, 50);
    assert!(engine.key_event(&mut out, 88, false).unwrap());
    assert_eq!(out.events, ["down:500,400", "up"]);
    assert!(engine.enabled && !engine.needs_release());
}

#[test]
fn physical_down_during_tap_keeps_ownership_through_stop() {
    let (mut e, mut out) = engine(HashMap::from([(88, vec![tap()])]));
    assert!(e.key_event(&mut out, 88, true).unwrap());
    assert!(!e.key_event(&mut out, 49, true).unwrap());
    e.stop(&mut out).unwrap();
    assert!(!e.key_event(&mut out, 49, false).unwrap());
    assert!(e.key_event(&mut out, 88, false).unwrap());
    assert_eq!(out.events, ["key-down:49"]);
    assert!(!e.needs_release());
}

fn worker() -> Worker<Fake> {
    worker_with_foreground_notifications(false)
}
fn worker_with_foreground_notifications(foreground_notifications: bool) -> Worker<Fake> {
    let mut supported = [false; 256];
    supported[69] = true;
    supported[70] = true;
    Worker::new(
        Fake {
            foreground: 42,
            game_pid: Some(101),
            bounds: Some(crate::worker::Geometry {
                client: [-1000, -500, 3000, 1500],
                ..Default::default()
            }),
            ..Fake::default()
        },
        supported,
        Arc::new(Shared::default()),
        foreground_notifications,
    )
}
fn profile(bindings: HashMap<Key, Vec<Action>>) -> Profile {
    Profile {
        bindings,
        suppress: true,
    }
}
fn events(w: &Worker<Fake>) -> Vec<Event> {
    std::iter::from_fn(|| w.shared.poll()).collect()
}
fn press(w: &mut Worker<Fake>, key: Key) {
    assert!(w.key(key, true));
    assert!(w.key(key, false));
}
fn enable(w: &mut Worker<Fake>, bindings: HashMap<Key, Vec<Action>>) {
    press(w, 0x77);
    let request = events(w).pop().unwrap();
    assert_eq!((request.kind, request.cue, request.window), (START, 0, 42));
    w.command(Command::Start(
        profile(bindings),
        request.window,
        request.ticket,
    ));
    let running = events(w).pop().unwrap();
    assert_eq!(
        (running.kind, running.cue, running.ticket),
        (RUNNING, 1, request.ticket)
    );
}

fn spam(vk: Key) -> Vec<Action> {
    vec![
        action(Kind::Pulse(vk), 1, 0),
        action(Kind::PulseClick, 1, 16),
        repeat(),
    ]
}

#[test]
fn missing_passthrough_up_is_confirmed_without_timing_out_intercepted_keys() {
    for suppress in [false, true] {
        let mut w = worker();
        let mut p = profile(HashMap::from([(0x1000 | 50, spam(49))]));
        p.suppress = suppress;
        w.command(Command::Start(p, 42, w.shared.ticket()));
        assert_eq!(events(&w)[0].kind, RUNNING);
        assert_eq!(w.key(50, true), suppress);
        w.service(); // async state may not yet reflect the down
        if !suppress {
            w.platform.physical = Some(50);
        }
        w.platform.time = ms(25);
        w.service();
        assert!(w.action_deadline().is_some());
        w.platform.physical = None;
        w.platform.time = ms(50);
        w.service();
        assert!(w.action_deadline().is_some());
        w.platform.time = ms(75);
        w.service();
        assert_eq!(w.action_deadline().is_some(), suppress);
        w.platform.time = ms(60_000);
        w.service();
        assert_eq!(w.action_deadline().is_some(), suppress);
        if suppress {
            assert!(w.key(50, false));
        }
        assert_eq!(w.key(50, true), suppress);
        assert!(w.action_deadline().is_some());
        assert_eq!(w.key(50, false), suppress);
        assert!(w.action_deadline().is_none());
    }
}

#[cfg(windows)]
#[test]
fn release_during_skill_output_cancels_the_loop_and_allows_a_fresh_press() {
    use crate::windows::{route_input, service_inputs};
    use std::cell::RefCell;

    for skill in [49, 50] {
        let mut w = worker();
        enable(&mut w, HashMap::from([(50, spam(skill))]));
        let state = RefCell::new(Some(w));
        let input = |down| route_input(&state, 50, down, (0, 0));
        assert!(input(true));
        let mut state_guard = state.borrow_mut();
        let w = state_guard.as_mut().unwrap();
        w.platform.time = ms(16);
        w.service();
        // A hardware up arrives inside the pump's mutable borrow.
        let blocked = input(false);
        w.platform.time = ms(32);
        service_inputs(w);
        assert_eq!(w.platform.events.len(), 8, "unexpected third cycle");
        assert!(w.action_deadline().is_none());
        assert!(blocked);
        drop(state_guard);
        assert!(input(true));
        assert!(input(false));
        assert_eq!(state.borrow().as_ref().unwrap().platform.events.len(), 12);
    }
}

#[cfg(windows)]
#[test]
fn releasing_old_key_inside_new_skill_does_not_cancel_the_new_loop() {
    use crate::windows::{route_input, service_inputs};
    use std::cell::RefCell;
    use std::rc::Rc;

    let mut w = worker();
    enable(&mut w, HashMap::from([(50, spam(49)), (51, spam(50))]));
    let state = Rc::new(RefCell::new(Some(w)));
    let input = |key, down| route_input(&state, key, down, (0, 0));
    assert!(input(50, true));
    let nested = Rc::downgrade(&state);
    state.borrow_mut().as_mut().unwrap().platform.on_pulse = Some(Box::new(move || {
        assert!(route_input(&nested.upgrade().unwrap(), 50, false, (0, 0)));
    }));
    assert!(input(51, true));
    {
        let mut guard = state.borrow_mut();
        let w = guard.as_mut().unwrap();
        assert!(!w.platform.input_pending());
        service_inputs(w);
        w.platform.time = ms(16);
        service_inputs(w);
        assert_eq!(
            &w.platform.events[8..],
            ["key-down:50", "key-up:50", "here", "up"]
        );
    }
    assert!(input(51, false));
    assert!(state.borrow().as_ref().unwrap().action_deadline().is_none());
}

#[cfg(windows)]
#[test]
fn nested_release_or_emergency_between_selection_and_click_skips_the_click() {
    use crate::windows::{route_input, service_inputs};
    use std::cell::RefCell;
    use std::rc::Rc;

    for emergency in [false, true] {
        let mut w = worker();
        enable(&mut w, HashMap::from([(50, spam(49))]));
        let state = Rc::new(RefCell::new(Some(w)));
        assert!(route_input(&state, 50, true, (0, 0)));
        let nested = Rc::clone(&state);
        let mut guard = state.borrow_mut();
        let w = guard.as_mut().unwrap();
        w.platform.on_pulse = Some(Box::new(move || {
            let input = |key, down| route_input(&nested, key, down, (0, 0));
            assert!(input(50, true)); // hardware repeat
            if emergency {
                assert!(input(0x7b, true));
                assert!(input(0x7b, false));
            }
            assert!(input(50, false));
        }));
        w.platform.time = ms(16);
        service_inputs(w);
        assert!(w.action_deadline().is_none());
        w.platform.time = ms(10_000);
        service_inputs(w);
        assert_eq!(
            w.platform.events,
            [
                "key-down:49",
                "key-up:49",
                "here",
                "up",
                "key-down:49",
                "key-up:49"
            ]
        );
        let reports = events(w);
        if emergency {
            assert_eq!(reports.len(), 1);
            assert_eq!((reports[0].reason, reports[0].cue), (Reason::F12 as i32, 3));
        } else {
            assert!(reports.is_empty());
        }
    }
}

#[test]
fn overlapping_legacy_spam_keys_switch_without_stopping_or_resuming() {
    // Older profiles: physical 2 -> skill 1, physical 3 -> skill 2.
    let mut w = worker();
    enable(&mut w, HashMap::from([(50, spam(49)), (51, spam(50))]));
    assert!(w.key(50, true));
    assert!(w.key(51, true));
    assert!(w.key(50, true)); // OS repeat of the superseded trigger
    w.platform.time = ms(16);
    w.service();
    assert!(w.key(50, false));
    w.platform.time = ms(32);
    w.service();
    assert!(w.key(51, false));
    assert!(events(&w).is_empty());
    assert_eq!(
        w.platform.events,
        [
            "key-down:49",
            "key-up:49",
            "here",
            "up",
            "key-down:50",
            "key-up:50",
            "here",
            "up",
            "key-down:50",
            "key-up:50",
            "here",
            "up",
            "key-down:50",
            "key-up:50",
            "here",
            "up"
        ]
    );
    assert!(w.action_deadline().is_none());
    press(&mut w, 50);
    assert_eq!(
        &w.platform.events[16..],
        ["key-down:49", "key-up:49", "here", "up"]
    );
}

#[test]
fn timed_tap_can_use_a_swallowed_trigger_even_if_it_is_still_down() {
    let (mut e, mut out) = engine(HashMap::from([
        (50, vec![action(Kind::Pulse(49), 1, 0)]),
        (81, vec![action(Kind::Tap(50), 7, 0)]),
    ]));
    assert!(e.key_event(&mut out, 50, true).unwrap());
    out.physical = Some(50);
    assert!(e.key_event(&mut out, 81, true).unwrap());
    advance(&mut e, &mut out, 7);
    assert!(e.key_event(&mut out, 81, false).unwrap());
    assert!(e.key_event(&mut out, 50, false).unwrap());
    assert_eq!(
        out.events,
        ["key-down:49", "key-up:49", "key-down:50", "key-up:50"]
    );
    assert!(e.enabled && !e.needs_release());
}

#[test]
fn unsuppressed_trigger_continues_clicks_and_resumes_taps_on_release() {
    let (mut e, mut out) = (Engine::new(), Fake::default());
    e.configure(
        &mut out,
        HashMap::from([
            (50, vec![action(Kind::Pulse(49), 1, 0)]),
            (
                51,
                vec![
                    action(Kind::Pulse(50), 1, 0),
                    action(Kind::PulseClick, 1, 16),
                    repeat(),
                ],
            ),
        ]),
        false,
    )
    .unwrap();
    e.start().unwrap();
    assert!(!e.key_event(&mut out, 50, true).unwrap());
    assert!(!e.key_event(&mut out, 51, true).unwrap());
    assert_eq!(out.events, ["key-down:49", "key-up:49", "here", "up"]);
    assert!(!e.key_event(&mut out, 50, false).unwrap());
    advance(&mut e, &mut out, 16);
    assert!(!e.key_event(&mut out, 51, false).unwrap());
    assert_eq!(&out.events[4..], ["key-down:50", "key-up:50", "here", "up"]);
    assert!(e.enabled && !e.needs_release());
}

#[test]
fn same_key_repeats_and_fast_play_switch_cleanly() {
    let mut w = worker();
    enable(
        &mut w,
        HashMap::from([
            (
                49,
                vec![
                    action(Kind::Pulse(49), 1, 0),
                    action(Kind::PulseClick, 1, 16),
                    repeat(),
                ],
            ),
            (
                50,
                vec![
                    action(Kind::Tap(50), 7, 7),
                    action(Kind::Here, 7, 7),
                    repeat(),
                ],
            ),
        ]),
    );
    assert!(w.key(49, true));
    assert!(w.key(49, true));
    w.platform.time = ms(16);
    w.service();
    assert!(w.key(50, true));
    assert!(w.key(49, false));
    w.platform.time = ms(23);
    w.service();
    w.platform.time = ms(30);
    w.service();
    assert!(w.key(50, false));
    assert_eq!(
        w.platform.events,
        [
            "key-down:49",
            "key-up:49",
            "here",
            "up",
            "key-down:49",
            "key-up:49",
            "here",
            "up",
            "key-down:50",
            "key-up:50",
            "here",
            "up"
        ]
    );
    assert!(events(&w).is_empty() && w.action_deadline().is_none());
    press(&mut w, 49);
    assert_eq!(w.platform.events.len(), 16);
}

#[test]
fn event_notifications_coalesce_and_rearm_after_the_queue_drains() {
    let mut w = worker();
    press(&mut w, 0x77);
    assert!(!w.shared.notify(|_| panic!("no destination yet")));
    w.shared.set_notification_window(12);
    assert!(!w.shared.notify(|window| {
        assert_eq!(window, 12);
        true
    }));
    press(&mut w, 0x7b);
    assert!(!w.shared.notify(|_| panic!("notification already posted")));
    let batch = events(&w);
    assert_eq!((batch[0].kind, batch[1].kind), (START, STOPPED));
    assert!(!w.shared.notify(|_| panic!("queue is empty")));

    press(&mut w, 0x75);
    assert!(w.shared.notify(|_| false));
    assert!(!w.shared.notify(|window| {
        assert_eq!(window, 12);
        true
    }));
    w.shared.set_notification_window(24);
    assert!(!w.shared.notify(|window| {
        assert_eq!(window, 24);
        true
    }));
    let batch = events(&w);
    assert_eq!((batch[0].kind, batch[1].kind), (STOPPED, POINT));
}

#[test]
fn f12_invalidates_delayed_ui_start_and_does_not_repeat() {
    let mut w = worker();
    press(&mut w, 0x77);
    let ticket = events(&w)[0].ticket;
    assert!(w.key(0x7b, true));
    assert!(w.key(0x7b, true));
    assert!(w.key(0x7b, false));
    w.command(Command::Start(profile(simple()), 42, ticket));
    let events = events(&w);
    assert_eq!(events.len(), 1);
    assert_eq!(
        (events[0].kind, events[0].reason, events[0].cue),
        (STOPPED, Reason::F12 as i32, 3)
    );
    assert!(!w.key(69, true));
    assert!(w.platform.events.is_empty());
}

#[test]
fn failed_start_never_announces_enabled() {
    let mut w = worker();
    let ticket = w.shared.invalidate();
    w.command(Command::Start(profile(simple()), 99, ticket));
    let event = events(&w)[0];
    assert_eq!(
        (event.kind, event.reason, event.cue),
        (ERROR, Reason::Foreground as i32, 4)
    );
    let ticket = w.shared.invalidate();
    w.command(Command::Start(
        profile(HashMap::from([(69, vec![hold(10000, -25)])])),
        42,
        ticket,
    ));
    let event = events(&w)[0];
    assert_eq!(
        (event.kind, event.reason, event.x, event.y),
        (ERROR, Reason::OutsideDisplay as i32, 10000, -25)
    );
}

#[test]
fn focus_is_checked_before_delayed_actions_and_pause_releases() {
    let mut w = worker();
    enable(
        &mut w,
        HashMap::from([(88, vec![action(Kind::Tap(49), 10, 10), hold(500, 400)])]),
    );
    w.key(88, true);
    assert_eq!(w.service(), Some(ms(10)));
    w.platform.time = ms(9);
    assert_eq!(w.service(), Some(ms(10)));
    assert_eq!(w.platform.events, ["key-down:49"]);
    w.platform.time = ms(10);
    assert_eq!(w.service(), Some(ms(20)));
    assert_eq!(w.platform.events, ["key-down:49", "key-up:49"]);
    w.platform.foreground = 52;
    w.platform.time = ms(20);
    assert_eq!(w.service(), None);
    let paused = events(&w)[0];
    assert_eq!(
        (paused.kind, paused.reason, paused.cue),
        (STOPPED, Reason::Focus as i32, 2)
    );
    assert!(w.key(88, false));
    assert_eq!(w.platform.events, ["key-down:49", "key-up:49"]);
}

#[test]
fn paused_worker_has_no_deadline_and_enabled_worker_still_checks_focus() {
    let mut w = worker();
    assert_eq!(w.service(), None);
    w.platform.time = ms(5000);
    assert_eq!(w.service(), None);
    enable(&mut w, simple());
    assert_eq!(w.service(), Some(ms(5025)));
    assert!(w.key(69, true));

    w.platform.foreground = 52;
    w.platform.time = ms(5024);
    assert_eq!(w.service(), Some(ms(5025)));
    assert!(events(&w).is_empty());
    w.platform.time = ms(5025);
    assert_eq!(w.service(), None);
    assert_eq!(events(&w)[0].reason, Reason::Focus as i32);
    assert_eq!(w.platform.events, ["down:100,200", "up"]);
    assert!(w.key(69, false));

    press(&mut w, 0x75);
    press(&mut w, 0x7b);
    let paused = events(&w);
    assert_eq!((paused[1].kind, paused[2].cue), (POINT, 3));
    assert_eq!(w.service(), None);
}

#[test]
fn foreground_notifications_extend_only_idle_enabled_maintenance() {
    let mut w = worker_with_foreground_notifications(true);
    enable(&mut w, simple());
    assert_eq!(w.service(), Some(ms(250)));
    w.platform.time = ms(25);
    assert_eq!(w.service(), Some(ms(250)));

    assert!(w.key(69, true));
    assert_eq!(w.service(), Some(ms(50)));
    w.platform.time = ms(30);
    w.platform.foreground = 52;
    w.foreground_changed();
    assert_eq!(events(&w)[0].reason, Reason::Focus as i32);
    assert_eq!(w.platform.events, ["down:100,200", "up"]);
    assert!(w.key(69, false));
    assert_eq!(w.service(), None);
}

#[test]
fn foreground_notification_pauses_an_idle_worker_before_its_watchdog() {
    let mut w = worker_with_foreground_notifications(true);
    enable(&mut w, simple());
    assert_eq!(w.service(), Some(ms(250)));
    w.platform.time = ms(10);
    w.platform.foreground = 52;
    w.foreground_changed();
    assert_eq!(events(&w)[0].reason, Reason::Focus as i32);
    assert_eq!(w.service(), None);
}

#[test]
fn paused_worker_retries_owned_inputs_until_both_are_released() {
    let mut w = worker_with_foreground_notifications(true);
    enable(&mut w, HashMap::from([(69, vec![hold(100, 200), tap()])]));
    assert_eq!(w.service(), Some(ms(250)));
    assert!(w.key(69, true));
    w.platform.fail_key_up = true;
    w.platform.fail_mouse_up = true;
    w.command(Command::Stop(
        Reason::F12 as i32,
        true,
        w.shared.invalidate(),
    ));
    assert_eq!(events(&w)[0].kind, ERROR);
    w.platform.events.clear();

    w.platform.time = ms(24);
    assert_eq!(w.service(), Some(ms(25)));
    assert!(w.platform.events.is_empty());
    w.platform.time = ms(25);
    w.platform.fail_mouse_up = false;
    assert_eq!(w.service(), Some(ms(50)));
    assert_eq!(w.platform.events, ["key-up:49", "up"]);
    w.platform.time = ms(50);
    w.platform.fail_key_up = false;
    assert_eq!(w.service(), None);
    assert_eq!(w.platform.events, ["key-up:49", "up", "key-up:49"]);
    assert!(events(&w).is_empty());
}

#[test]
fn f6_and_key_capture_are_paused_and_keep_pairs() {
    let mut w = worker();
    enable(&mut w, simple());
    assert!(w.key(69, true));
    w.platform.cursor = Some((-100, 75)); // User moves before capturing.
    press(&mut w, 0x75);
    let captured = events(&w);
    assert_eq!(
        (
            captured[1].kind,
            captured[1].x,
            captured[1].y,
            captured[0].cue
        ),
        (POINT, -100, 75, 2)
    );
    assert_eq!(w.platform.events, ["down:100,200", "up"]);
    assert!(w.key(69, false));
    w.command(w.shared.request_capture(Capture::Key));
    assert_eq!(events(&w)[0].cue, 0);
    assert!(!w.key(16, true));
    assert!(!w.key(16, false));
    press(&mut w, 70);
    assert_eq!((events(&w)[0].kind, w.platform.events.len()), (KEY, 2));
}

#[test]
fn f8_pause_and_shutdown_clean_up_without_replaying() {
    let mut w = worker();
    enable(&mut w, simple());
    w.key(69, true);
    w.key(70, true);
    w.key(69, false);
    assert!(w.key(0x77, true));
    assert!(w.key(0x77, true));
    assert!(w.key(0x77, false));
    let pause = events(&w);
    assert_eq!(pause.len(), 1);
    assert_eq!((pause[0].reason, pause[0].cue), (Reason::F8 as i32, 2));
    w.shutdown();
    assert_eq!(w.platform.events, ["down:100,200", "move:-300,400", "up"]);
}

fn repeat() -> Action {
    action(Kind::Loop, 1, 0)
}

#[test]
fn emergency_invalidates_queued_captures_and_replacements() {
    for capture in [
        Capture::Key,
        Capture::BindPoint,
        Capture::Preset,
        Capture::Point {
            hint: 42,
            request: 42,
        },
    ] {
        let mut w = worker();
        let pending = w.shared.request_capture(capture);
        press(&mut w, 0x7b);
        w.command(pending);
        assert!(!w.mouse_button(1, true, (55, 66)));
        assert!(!w.mouse_button(1, false, (55, 66)));
        assert!(!w.key(69, true));
        assert!(!w.key(69, false));
        let log = events(&w);
        assert_eq!(log.len(), 1);
        assert_eq!(log[0].reason, Reason::F12 as i32);
    }
    let mut w = worker();
    let old = w.shared.request_capture(Capture::Key);
    let next = w.shared.request_capture(Capture::Point {
        hint: 42,
        request: 7,
    });
    w.command(old);
    w.command(next);
    assert!(!w.key(69, true));
    assert!(w.mouse_button(1, true, (55, 66)));
    w.shared.invalidate();
    assert!(w.mouse_button(1, false, (55, 66)));
}

#[test]
fn key_capture_expires_and_respects_cancellation_before_queue_drain() {
    let mut w = worker();
    w.command(w.shared.request_capture(Capture::Key));
    assert_eq!(w.service(), Some(ms(15000)));
    w.platform.time = ms(15000);
    assert!(!w.key(69, true));
    assert!(!w.key(69, false));
    assert_eq!(
        events(&w).last().unwrap().reason,
        Reason::CaptureCancelled as i32
    );
    w.command(w.shared.request_capture(Capture::Key));
    w.shared.invalidate();
    assert!(!w.key(69, true));
    assert!(!w.key(69, false));
    w.command(w.shared.request_capture(Capture::Key));
    press(&mut w, 70);
    let e = events(&w).pop().unwrap();
    assert_eq!((e.kind, e.ticket), (KEY, w.shared.ticket()));
}

#[test]
fn key_up_checks_focus_before_restoring_but_always_pairs() {
    let mut w = worker();
    enable(
        &mut w,
        HashMap::from([(81, vec![action(Kind::Visit((505, 610)), 16, 16), repeat()])]),
    );
    w.platform.cursor = Some((35, 40));
    assert!(w.key(81, true));
    w.platform.foreground = 52;
    assert!(w.key(81, false));
    w.foreground_changed();
    assert_eq!(w.platform.events, ["down:505,610", "up"]);
    assert_eq!(events(&w).last().unwrap().reason, Reason::Focus as i32);
    assert!(!w.key(81, false));
}

#[test]
fn physical_drag_skips_clicks_and_resumes_on_next_cycle() {
    let mut w = worker();
    enable(
        &mut w,
        HashMap::from([(2, vec![action(Kind::PulseClick, 1, 16), repeat()])]),
    );
    assert!(!w.mouse_button(1, true, (1, 1)));
    assert!(w.mouse_button(2, true, (1, 1)));
    w.platform.time = ms(16);
    w.service();
    assert!(w.platform.events.is_empty());
    assert!(!w.mouse_button(1, false, (2, 3)));
    w.platform.time = ms(32);
    w.service();
    assert_eq!(w.platform.events, ["here", "up"]);
    assert!(w.mouse_button(2, false, (2, 3)));
}

#[test]
fn physical_left_takes_over_owned_click_or_hold_including_stop() {
    for kind in [Kind::Hold((4, 5)), Kind::Click((4, 5)), Kind::Visit((4, 5))] {
        let mut w = worker();
        enable(&mut w, HashMap::from([(69, vec![action(kind, 10, 0)])]));
        assert!(w.key(69, true));
        assert!(!w.mouse_button(1, true, (4, 5)));
        assert!(w.key(69, false));
        w.platform.time = ms(10);
        w.service();
        press(&mut w, 0x7b);
        assert!(!w.mouse_button(1, false, (7, 9)));
        assert_eq!(w.platform.events, ["down:4,5"]);
    }
}

#[test]
fn fastest_play_uses_four_phases_and_cancels_on_release() {
    let plan = vec![
        action(Kind::Tap(49), 7, 8),
        action(Kind::Here, 9, 10),
        repeat(),
    ];
    let (mut e, mut out) = engine(HashMap::from([(81, plan)]));
    assert!(e.key_event(&mut out, 81, true).unwrap());
    e.key_event(&mut out, 81, true).unwrap();
    assert_eq!(out.events, ["key-down:49"]);
    for at in [7, 15, 24, 34] {
        assert_eq!(e.deadline(), Some(ms(at)));
        advance(&mut e, &mut out, at);
    }
    assert_eq!(
        out.events,
        ["key-down:49", "key-up:49", "here", "up", "key-down:49"]
    );
    assert!(e.key_event(&mut out, 81, false).unwrap());
    advance(&mut e, &mut out, 999);
    assert_eq!(out.events.last().unwrap(), "key-up:49");
    assert!(!e.needs_release() && e.deadline().is_none());
}

#[test]
fn pin_refreshes_and_transfers_without_an_extra_click() {
    let mut plans = simple();
    plans.insert(81, vec![action(Kind::Hold((5, 6)), 1, 16), repeat()]);
    let (mut e, mut out) = engine(plans);
    e.key_event(&mut out, 69, true).unwrap();
    e.key_event(&mut out, 81, true).unwrap();
    advance(&mut e, &mut out, 16);
    e.key_event(&mut out, 69, false).unwrap();
    e.key_event(&mut out, 81, false).unwrap();
    advance(&mut e, &mut out, 32);
    assert_eq!(out.events, ["down:100,200", "move:5,6", "move:5,6", "up"]);
}

#[test]
fn double_escape_and_opening_finish_once_even_after_short_tap() {
    let esc = |gap| action(Kind::Pulse(27), 1, gap);
    let mut plans = simple();
    plans.insert(81, vec![esc(16), esc(0)]);
    plans.insert(
        82,
        vec![
            esc(10),
            action(Kind::Pulse(50), 1, 0),
            action(Kind::PulseClick, 1, 0),
            esc(0),
        ],
    );
    let (mut e, mut out) = engine(plans);
    e.key_event(&mut out, 81, true).unwrap();
    e.key_event(&mut out, 81, false).unwrap();
    advance(&mut e, &mut out, 15);
    assert_eq!(out.events.len(), 2);
    advance(&mut e, &mut out, 16);
    assert_eq!(
        out.events,
        ["key-down:27", "key-up:27", "key-down:27", "key-up:27"]
    );
    out.events.clear();
    e.key_event(&mut out, 82, true).unwrap();
    advance(&mut e, &mut out, 26);
    e.key_event(&mut out, 82, true).unwrap();
    advance(&mut e, &mut out, 999);
    assert_eq!(
        out.events,
        [
            "key-down:27",
            "key-up:27",
            "key-down:50",
            "key-up:50",
            "here",
            "up",
            "key-down:27",
            "key-up:27"
        ]
    );
}

#[test]
fn hand_target_waits_off_hand_reselects_and_restores_on_release() {
    let hand = crate::engine::Hand {
        left: -300,
        top: 10,
        right: 0,
        bottom: 100,
        count: 3,
        keys: [51, 50, 49, 0, 0],
    };
    let plan = vec![
        action(Kind::HandKey(hand), 1, 0),
        action(Kind::Visit((25, 70)), 16, 16),
        action(Kind::Return, 1, 16),
        repeat(),
    ];
    let mut plans = simple();
    plans.insert(81, plan);
    let (mut e, mut out) = engine(plans);
    e.key_event(&mut out, 69, true).unwrap();
    out.cursor = Some((-301, 50));
    e.key_event(&mut out, 81, true).unwrap();
    assert_eq!(out.events, ["down:100,200", "up"]);
    out.events.clear();
    out.cursor = Some((-200, 10));
    advance(&mut e, &mut out, 16);
    assert_eq!(out.events, ["key-down:50", "key-up:50", "down:25,70"]);
    advance(&mut e, &mut out, 32);
    advance(&mut e, &mut out, 48);
    assert_eq!(out.cursor, Some((-200, 10)));
    out.cursor = Some((0, 100));
    advance(&mut e, &mut out, 64);
    e.key_event(&mut out, 81, false).unwrap();
    assert_eq!(
        &out.events[5..],
        ["key-down:49", "key-up:49", "down:25,70", "up", "move:0,100"]
    );
    assert_eq!(e.deadline(), None);
}

#[test]
fn point_return_waits_for_release_and_respects_manual_motion() {
    let plan = vec![
        action(Kind::Position((7, 8)), 1, 1),
        action(Kind::Click((7, 8)), 10, 0),
        action(Kind::ReturnOnUp, 1, 50),
        action(Kind::Return, 1, 0),
    ];
    let (mut e, mut out) = engine(HashMap::from([(81, plan)]));
    e.key_event(&mut out, 81, true).unwrap();
    assert_eq!(out.events, ["move:7,8"]);
    assert_eq!(e.deadline(), Some(ms(1)));
    advance(&mut e, &mut out, 1);
    assert_eq!(e.deadline(), Some(ms(11)));
    advance(&mut e, &mut out, 11);
    advance(&mut e, &mut out, 100);
    assert_eq!(out.events, ["move:7,8", "down:7,8", "up"]);
    e.key_event(&mut out, 81, false).unwrap();
    assert_eq!(e.deadline(), Some(ms(150)));
    advance(&mut e, &mut out, 150);
    assert_eq!(out.cursor, Some((-100, 75)));
    e.key_event(&mut out, 81, true).unwrap();
    e.key_event(&mut out, 81, false).unwrap();
    advance(&mut e, &mut out, 151);
    advance(&mut e, &mut out, 161);
    out.cursor = Some((42, 42));
    advance(&mut e, &mut out, 211);
    assert_eq!(out.cursor, Some((42, 42)));
    assert_eq!(e.active_key, None);
}

#[test]
fn emergency_cancels_held_click_and_retries_failed_pulse_release() {
    let mut w = worker();
    enable(
        &mut w,
        HashMap::from([(81, vec![action(Kind::Here, 20, 10), repeat()])]),
    );
    w.key(81, true);
    press(&mut w, 0x7b);
    w.platform.time = ms(100);
    assert_eq!(w.service(), None);
    assert_eq!(w.platform.events, ["here", "up"]);
    let (mut e, mut out) = engine(HashMap::from([(
        81,
        vec![
            action(Kind::Pulse(49), 1, 0),
            action(Kind::PulseClick, 1, 16),
            repeat(),
        ],
    )]));
    out.fail_key_up = true;
    assert!(e.key_event(&mut out, 81, true).is_err());
    assert!(e.needs_release() && !e.enabled);
    out.fail_key_up = false;
    e.stop(&mut out).unwrap();
    assert!(!e.needs_release());
    assert!(!out.events.iter().any(|v| v == "here"));
}

#[test]
fn repeat_stops_in_the_gap_and_does_not_restart_when_superseded() {
    let mut plans = simple();
    plans.insert(
        81,
        vec![
            action(Kind::Pulse(49), 1, 5),
            action(Kind::PulseClick, 1, 16),
            repeat(),
        ],
    );
    let (mut e, mut out) = engine(plans);
    e.key_event(&mut out, 81, true).unwrap();
    e.key_event(&mut out, 81, false).unwrap();
    advance(&mut e, &mut out, 5);
    assert_eq!(out.events, ["key-down:49", "key-up:49"]);
    e.key_event(&mut out, 81, true).unwrap();
    advance(&mut e, &mut out, 10);
    e.key_event(&mut out, 69, true).unwrap();
    advance(&mut e, &mut out, 26);
    e.key_event(&mut out, 81, false).unwrap();
    e.key_event(&mut out, 69, false).unwrap();
    assert_eq!(&out.events[4..], ["here", "up", "down:100,200", "up"]);
}

#[test]
fn exact_mouse_chords_keep_their_release_after_modifiers_change() {
    let mut w = worker();
    enable(
        &mut w,
        HashMap::from([
            (0x1102, vec![action(Kind::PulseClick, 1, 16), repeat()]),
            (0x1002, vec![action(Kind::Pulse(65), 1, 0)]),
        ]),
    );
    assert!(!w.key(162, true));
    assert!(!w.key(160, true));
    assert!(!w.mouse_button(2, true, (1, 2)));
    assert!(!w.mouse_button(2, false, (1, 2)));
    assert!(!w.key(160, false));
    assert!(w.mouse_button(2, true, (1, 2)));
    assert!(!w.key(162, false));
    assert!(w.mouse_button(2, true, (1, 2)));
    assert!(w.mouse_button(2, false, (1, 2)));
    w.service();
    assert_eq!(w.platform.events, ["here", "up"]);
    press(&mut w, 2);
    assert_eq!(&w.platform.events[2..], ["key-down:65", "key-up:65"]);
}

#[test]
fn preset_stop_invalidates_start_and_releases_even_with_extra_modifiers() {
    let mut w = worker();
    enable(&mut w, simple());
    assert!(w.key(69, true));
    let ticket = w.shared.ticket();
    assert!(!w.key(163, true));
    assert!(!w.key(161, true));
    assert!(w.key(120, true));
    assert_ne!(ticket, w.shared.ticket());
    assert!(!w.key(163, false));
    assert!(w.key(120, true));
    assert!(w.key(120, false));
    assert!(w.key(69, false));
    let stopped = events(&w);
    assert_eq!(stopped.len(), 1);
    assert_eq!(stopped[0].reason, Reason::PresetStop as i32);
    assert_eq!(w.platform.events, ["down:100,200", "up"]);
}

#[test]
fn record_consumes_only_one_physical_click_and_can_be_cancelled() {
    let mut w = worker();
    assert!(!w.mouse_button(1, true, (0, 0)));
    assert!(!w.mouse_button(1, false, (0, 0)));
    w.command(w.shared.request_capture(Capture::Point {
        hint: 42,
        request: 0,
    }));
    assert_eq!(events(&w)[0].reason, Reason::RecordReady as i32);
    assert!(w.mouse_button(1, true, (-72, 85)));
    assert!(w.mouse_button(1, false, (0, 0)));
    let point = events(&w).pop().unwrap();
    assert_eq!(
        (point.kind, point.x, point.y, point.request),
        (crate::worker::RECORDED, -72, 85, 0)
    );
    assert!(!w.mouse_button(1, true, (0, 0)));
    assert!(!w.mouse_button(1, false, (0, 0)));
    w.command(w.shared.request_capture(Capture::Point {
        hint: 42,
        request: 0,
    }));
    press(&mut w, 0x7b);
    assert!(!w.mouse_button(1, true, (0, 0)));
    assert!(w.platform.events.is_empty());
}

#[test]
fn record_shortcut_releases_hold_and_never_arms_a_mouse_click() {
    let mut w = worker();
    enable(&mut w, simple());
    assert!(w.key(69, true));
    let ticket = w.shared.ticket();
    w.key(162, true);
    press(&mut w, 121);
    assert_ne!(w.shared.ticket(), ticket);
    assert_eq!(w.platform.events, ["down:100,200", "up"]);
    assert!(w.key(69, false));
    press(&mut w, 121);
    w.key(162, false);
    let log = events(&w);
    assert_eq!((log[0].reason, log[0].cue), (Reason::Point as i32, 2));
    assert_eq!((log[1].kind, log[3].kind), (POINT, POINT));
    assert!(!w.mouse_button(1, true, (10, 50)));
    assert!(!w.key(69, true));
    assert_eq!(w.platform.events.len(), 2);
}

#[test]
fn f6_and_record_alias_sample_once_per_press_without_stealing_clicks() {
    let mut w = worker();
    w.command(Command::Shortcuts(0x178, 70));
    for key in [0x75, 70] {
        w.command(w.shared.request_capture(Capture::Point {
            hint: 42,
            request: 3,
        }));
        events(&w);
        w.platform.bounds.as_mut().unwrap().client = [-100, 20, 200, 100];
        w.platform.cursor = Some((-42, 80));
        assert!(w.key(key, true));
        w.platform.bounds.as_mut().unwrap().client = [0, 30, 500, 400];
        w.platform.cursor = Some((44, 91));
        assert!(w.key(key, true));
        assert!(w.key(key, false));
        press(&mut w, key);
        let log = events(&w);
        assert_eq!(log.len(), 4);
        assert_eq!(log[1].client, [-100, 20, 200, 100]);
        assert_eq!(log[3].client, [0, 30, 500, 400]);
        assert_eq!((log[1].kind, log[1].x, log[1].y), (POINT, -42, 80));
        assert_eq!((log[3].kind, log[3].x, log[3].y), (POINT, 44, 91));
        assert_eq!(w.service(), None);
        assert!(!w.mouse_button(1, true, (0, 0)));
        assert!(!w.mouse_button(1, false, (0, 0)));
    }
    w.command(Command::Shortcuts(0x178, 0));
    assert!(!w.key(70, true));
    assert!(!w.key(70, false));
    press(&mut w, 0x75);
    assert_eq!(events(&w)[1].kind, POINT);
    assert!(w.platform.events.is_empty());
}

#[test]
fn toolbar_recording_accepts_an_external_click_and_preserves_the_pair_after_stop() {
    let mut w = worker();
    w.platform.foreground = 99;
    w.platform.hit = Some(42);
    w.command(Command::Shortcuts(0x178, 0));
    w.command(w.shared.request_capture(Capture::Point {
        hint: 42,
        request: 17,
    }));
    assert_eq!(w.service(), Some(Duration::from_secs(15)));
    w.platform.bounds.as_mut().unwrap().client = [-500, 40, 1200, 720];
    assert!(w.mouse_button(1, true, (-112, 86)));
    press(&mut w, 0x7b);
    assert!(w.mouse_button(1, false, (0, 0)));
    assert!(!w.mouse_button(1, true, (0, 0)));
    let recorded: Vec<_> = events(&w)
        .into_iter()
        .filter(|e| e.kind == crate::worker::RECORDED)
        .collect();
    assert_eq!(recorded.len(), 1);
    let p = recorded[0];
    assert_eq!((p.window, p.client), (42, [-500, 40, 1200, 720]));
    assert_eq!((p.request, p.x, p.y), (17, -112, 86));
    assert_ne!(p.ticket, w.shared.ticket());
    assert!(w.platform.events.is_empty());
}

#[test]
fn recording_rejects_own_window_unrelated_window_and_expired_clicks() {
    let mut w = worker();
    for hit in [99, 43, 0] {
        w.platform.hit = Some(hit);
        w.command(w.shared.request_capture(Capture::Point {
            hint: 42,
            request: 0,
        }));
        assert!(!w.mouse_button(1, true, (4, 4)));
        assert!(!w.mouse_button(1, false, (4, 4)));
        assert!(events(&w).iter().all(|e| e.kind == STOPPED));
    }
    w.command(w.shared.request_capture(Capture::Point {
        hint: 42,
        request: 0,
    }));
    w.platform.time = Duration::from_secs(15);
    assert!(!w.mouse_button(1, true, (4, 4)));
    assert!(!w.mouse_button(1, false, (4, 4)));
    assert_eq!(
        events(&w).last().unwrap().reason,
        Reason::CaptureCancelled as i32
    );
}

#[test]
fn point_binding_cancels_on_escape_or_timeout_and_accepts_one_key() {
    let mut w = worker();
    w.command(w.shared.request_capture(Capture::BindPoint));
    press(&mut w, 27);
    assert!(!w.key(69, true));
    assert!(!w.key(69, false));
    w.command(w.shared.request_capture(Capture::BindPoint));
    w.platform.time = Duration::from_secs(15);
    assert!(!w.key(69, true));
    assert!(!w.key(69, false));
    assert!(events(&w).iter().all(|e| e.kind == STOPPED));
    w.command(w.shared.request_capture(Capture::BindPoint));
    press(&mut w, 70);
    assert_eq!(w.service(), None);
    let key = events(&w).pop().unwrap();
    assert_eq!(
        (key.kind, key.key, key.reason),
        (KEY, 70, Reason::PointBinding as i32)
    );
    assert!(!w.key(70, true));
}

#[test]
fn preset_capture_reads_keyboard_modifiers_and_side_buttons() {
    let mut w = worker();
    w.command(w.shared.request_capture(Capture::Preset));
    w.key(164, true);
    w.key(92, true);
    assert!(w.mouse_button(5, true, (0, 0)));
    assert!(w.mouse_button(5, false, (0, 0)));
    let capture = events(&w).pop().unwrap();
    assert_eq!((capture.kind, capture.key, capture.x), (7, 5, 12));
    assert!(!w.mouse_button(6, true, (0, 0)));
}

#[test]
fn preset_capture_expires_and_rejects_a_changed_target() {
    let mut w = worker();
    w.command(w.shared.request_capture(Capture::Preset));
    assert_eq!(w.service(), Some(Duration::from_secs(15)));
    w.platform.time = Duration::from_secs(15);
    assert_eq!(w.service(), None);
    assert!(!w.key(69, true));
    assert!(!w.key(69, false));
    w.command(w.shared.request_capture(Capture::Point {
        hint: 42,
        request: 0,
    }));
    w.platform.hit = Some(43);
    assert!(!w.mouse_button(1, true, (10, 50)));
    assert!(!w.mouse_button(1, false, (10, 50)));
    w.command(w.shared.request_capture(Capture::Point {
        hint: 42,
        request: 0,
    }));
    press(&mut w, 27);
    assert!(!w.mouse_button(1, true, (0, 0)));
    w.command(w.shared.request_capture(Capture::Preset));
    w.key(162, true);
    press(&mut w, 120);
    let log = events(&w);
    assert!(log.iter().all(|e| e.kind == STOPPED));
    assert_eq!(log.last().unwrap().reason, Reason::PresetStop as i32);
}

#[cfg(windows)]
mod reentrant {
    use super::*;
    use crate::windows::{route_input, service_inputs};
    use std::cell::RefCell;
    use std::rc::Rc;
    type State = Rc<RefCell<Option<Worker<Fake>>>>;
    fn init() -> State {
        let mut w = worker();
        enable(&mut w, HashMap::from([(49, spam(49)), (50, spam(50))]));
        Rc::new(RefCell::new(Some(w)))
    }

    fn input(s: &State, k: Key, d: bool) -> bool {
        route_input(s, k, d, (0, 0))
    }

    fn tick(s: &State, t: u64) {
        let mut guard = s.borrow_mut();
        let w = guard.as_mut().unwrap();
        w.platform.time = ms(t);
        service_inputs(w);
    }

    fn nested(s: &State, f: impl FnOnce(&State) + 'static) {
        let sc = s.clone();
        s.borrow_mut().as_mut().unwrap().platform.on_pulse = Some(Box::new(move || f(&sc)));
    }

    #[test]
    fn first_pulse_up_is_paired_and_cancels_click() {
        let s = init();
        nested(&s, |s| assert!(input(s, 49, false)));
        assert!(input(&s, 49, true));
        tick(&s, 1000);
        let guard = s.borrow();
        let w = guard.as_ref().unwrap();
        assert_eq!(w.platform.events.len(), 2);
        assert!(w.action_deadline().is_none());
    }

    #[test]
    fn takeover() {
        let s = init();
        assert!(input(&s, 49, true));
        nested(&s, |s| {
            assert!(input(s, 50, true));
        });
        tick(&s, 16);
        assert!(input(&s, 50, false));
        tick(&s, 32);
        let guard = s.borrow();
        let w = guard.as_ref().unwrap();
        assert_eq!(
            &w.platform.events[6..],
            ["key-down:50", "key-up:50", "here", "up"]
        );
        assert!(w.action_deadline().is_none());
    }

    #[test]
    fn pause() {
        let s = init();
        assert!(input(&s, 49, true));
        nested(&s, |s| {
            assert!(input(s, 0x77, true));
        });
        tick(&s, 16);
        assert!(input(&s, 0x77, false));
        tick(&s, 32);
        let guard = s.borrow();
        let w = guard.as_ref().unwrap();
        assert!(
            w.action_deadline().is_none(),
            "after F8: {:?}",
            w.platform.events
        );
    }

    #[test]
    fn emergency_without_trigger_release() {
        let s = init();
        assert!(input(&s, 49, true));
        nested(&s, |s| {
            assert!(input(s, 0x7b, true));
        });
        tick(&s, 16);
        assert!(input(&s, 0x7b, false));
        tick(&s, 32);
        let guard = s.borrow();
        let w = guard.as_ref().unwrap();
        assert!(w.action_deadline().is_none());
        assert_eq!(w.platform.events.len(), 6);
    }

    #[test]
    fn repeated_down_and_up_follow_nested_press() {
        let s = init();
        assert!(input(&s, 49, true));
        nested(&s, |s| assert!(input(s, 50, true)));
        tick(&s, 16);
        tick(&s, 516);
        let count = s.borrow().as_ref().unwrap().platform.events.len();
        assert!(input(&s, 50, true));
        assert!(input(&s, 50, false));
        assert_eq!(s.borrow().as_ref().unwrap().platform.events.len(), count);
    }

    #[test]
    fn ctrl_f9() {
        let s = init();
        assert!(input(&s, 49, true));
        input(&s, 162, true);
        nested(&s, |s| {
            assert!(input(s, 0x78, true));
        });
        tick(&s, 16);
        assert!(input(&s, 0x78, false));
        tick(&s, 32);
        assert!(s.borrow().as_ref().unwrap().action_deadline().is_none());
    }

    #[test]
    fn nested_up_skips_pending_click() {
        for key in [49, 50] {
            let s = init();
            assert!(input(&s, key, true));
            nested(&s, move |s| {
                assert!(input(s, key, false));
            });
            tick(&s, 16);
            tick(&s, 60000);
            let guard = s.borrow();
            let w = guard.as_ref().unwrap();
            assert!(w.action_deadline().is_none());
            assert_eq!(w.platform.events.len(), 6);
        }
    }

    #[test]
    fn nested_repress_replaces_old_cycle_once() {
        let s = init();
        assert!(input(&s, 49, true));
        nested(&s, |s| {
            assert!(input(s, 49, false));
            assert!(input(s, 49, true));
            assert!(input(s, 49, true));
        });
        tick(&s, 16);
        assert!(input(&s, 49, false));
        tick(&s, 32);
        let guard = s.borrow();
        let w = guard.as_ref().unwrap();
        assert_eq!(
            &w.platform.events[6..],
            ["key-down:49", "key-up:49", "here", "up"]
        );
        assert!(w.action_deadline().is_none());
    }

    #[test]
    fn nested_f6_captures_once_and_releases_trigger_after_stop() {
        let s = init();
        nested(&s, |s| {
            assert!(input(s, 0x75, true));
            assert!(input(s, 0x75, true));
            assert!(input(s, 0x75, false));
            assert!(!input(s, 50, true));
        });
        assert!(input(&s, 49, true));
        assert!(input(&s, 49, false));
        assert!(!input(&s, 50, false));
        let guard = s.borrow();
        let w = guard.as_ref().unwrap();
        let log = events(w);
        assert_eq!(
            log.iter().map(|e| e.kind).collect::<Vec<_>>(),
            [STOPPED, POINT]
        );
        assert_eq!((log[1].x, log[1].y), (-100, 75));
        assert_eq!(w.platform.events.len(), 2);
    }

    #[test]
    fn nested_custom_stop_tracks_exact_modifiers_in_fifo_order() {
        let s = init();
        s.borrow_mut()
            .as_mut()
            .unwrap()
            .command(Command::Shortcuts(0x1200 | 88, 0));
        nested(&s, |s| {
            assert!(!input(s, 160, true));
            assert!(input(s, 88, true));
            assert!(!input(s, 160, false));
            assert!(input(s, 88, false));
        });
        assert!(input(&s, 49, true));
        let guard = s.borrow();
        let w = guard.as_ref().unwrap();
        assert_eq!(events(w)[0].reason, Reason::PresetStop as i32);
        assert!(w.action_deadline().is_none());
        assert_eq!(w.platform.events.len(), 2);
    }

    #[test]
    fn nested_physical_drag_prevents_synthetic_click_until_up() {
        let s = init();
        nested(&s, |s| assert!(!route_input(s, 1, true, (10, 20))));
        assert!(input(&s, 49, true));
        tick(&s, 0);
        tick(&s, 16);
        assert_eq!(s.borrow().as_ref().unwrap().platform.events.len(), 4);
        assert!(!route_input(&s, 1, false, (20, 30)));
        tick(&s, 32);
        assert_eq!(
            &s.borrow().as_ref().unwrap().platform.events[4..],
            ["key-down:49", "key-up:49", "here", "up"]
        );
    }

    #[test]
    fn nested_passthrough_switch_does_not_swallow_repeat_or_up() {
        let mut w = worker();
        let mut p = profile(HashMap::from([(49, spam(51)), (50, spam(52))]));
        p.suppress = false;
        w.command(Command::Start(p, 42, w.shared.ticket()));
        let s = Rc::new(RefCell::new(Some(w)));
        nested(&s, |s| assert!(!input(s, 50, true)));
        assert!(!input(&s, 49, true));
        assert!(!input(&s, 50, true));
        assert!(!input(&s, 49, false));
        assert!(!input(&s, 50, false));
        let guard = s.borrow();
        let w = guard.as_ref().unwrap();
        assert_eq!(
            &w.platform.events[2..],
            ["key-down:52", "key-up:52", "here", "up"]
        );
        assert!(w.action_deadline().is_none());
    }

    #[test]
    fn nested_decision_survives_policy_change_before_drain() {
        let mut w = worker();
        enable(&mut w, HashMap::from([(49, spam(49))]));
        w.deferred_input(49, true, (0, 0), false);
        assert!(!w.key(49, true));
        assert!(!w.key(49, false));
        assert!(w.platform.events.is_empty());
        w.platform.foreground = 99;
        w.deferred_input(49, true, (0, 0), true);
        assert!(w.key(49, true));
        assert!(w.key(49, false));
        assert!(w.platform.events.is_empty());
    }
}

#[test]
fn wrong_application_rejects_hotkey_and_countdown_without_intercepting_macros() {
    for hotkey in [false, true] {
        let mut w = worker();
        w.platform.game_pid = None;
        let ticket = if hotkey {
            press(&mut w, 0x77);
            events(&w)[0].ticket
        } else {
            w.shared.invalidate()
        };
        w.command(Command::Start(profile(simple()), 42, ticket));
        let log = events(&w);
        assert_eq!(log.len(), 1);
        assert_eq!(
            (log[0].kind, log[0].reason),
            (ERROR, Reason::Foreground as i32)
        );
        assert!(!w.key(69, true));
        assert!(!w.key(69, false));
        assert!(w.platform.events.is_empty());
        assert!(w.platform.locked.is_none());
    }
}

#[test]
fn reused_window_or_exited_game_stops_and_cannot_auto_resume() {
    for pid in [None, Some(102)] {
        let mut w = worker();
        enable(&mut w, simple());
        assert!(w.key(69, true));
        w.platform.game_pid = pid;
        w.foreground_changed();
        assert_eq!(events(&w)[0].reason, Reason::Focus as i32);
        assert_eq!(w.platform.events.last().unwrap(), "up");
        assert!(w.key(69, false));
        w.platform.game_pid = Some(101);
        assert!(!w.key(69, true));
        assert!(w.platform.locked.is_none());
    }
}

#[test]
fn alt_tab_during_selection_cancels_even_zero_gap_click() {
    let mut w = worker();
    enable(&mut w, HashMap::from([(49, spam(49))]));
    w.platform.leave_on_pulse = true;
    assert!(w.key(49, true));
    assert!(w.key(49, false));
    assert_eq!(w.platform.events, ["key-down:49", "key-up:49"]);
    assert!(w.action_deadline().is_none());
    assert!(w.platform.locked.is_none());
}

#[test]
fn another_window_under_click_or_hold_never_receives_mouse_output() {
    for step in [
        Kind::PulseClick,
        Kind::Here,
        Kind::Visit((1, 2)),
        Kind::Hold((3, 4)),
        Kind::Click((5, 6)),
        Kind::Move((7, 8)),
        Kind::Position((9, 10)),
    ] {
        let mut w = worker();
        enable(&mut w, HashMap::from([(69, vec![action(step, 10, 0)])]));
        w.platform.hit = Some(77);
        assert!(w.key(69, true));
        assert_eq!(events(&w)[0].reason, Reason::OutsideGame as i32);
        assert!(w.platform.events.is_empty());
        assert!(w.key(69, false));
    }
}

fn switch_to_game(w: &mut Worker<Fake>) -> Event {
    w.platform.foreground = 52;
    w.foreground_changed();
    w.observe_foreground();
    assert!(events(w).is_empty());
    w.platform.foreground = 42;
    w.foreground_changed();
    w.observe_foreground();
    w.observe_foreground();
    let requests = events(w);
    assert_eq!(requests.len(), 1);
    assert_eq!(
        (requests[0].kind, requests[0].window),
        (crate::worker::GAME_FOCUSED, 42)
    );
    requests[0]
}

#[test]
fn first_focus_and_refocus_auto_enable_without_resuming_held_key() {
    for notifications in [false, true] {
        let mut w = worker_with_foreground_notifications(notifications);
        assert_eq!(
            w.observe_foreground(),
            if notifications { None } else { Some(ms(250)) }
        );
        assert!(events(&w).is_empty());
        let start = switch_to_game(&mut w);
        w.command(Command::AutoStart(profile(simple()), 42, start.ticket));
        assert_eq!(events(&w)[0].kind, RUNNING);
        assert!(w.key(69, true));
        w.platform.foreground = 52;
        w.foreground_changed();
        assert_eq!(events(&w)[0].reason, Reason::Focus as i32);
        assert_eq!(w.platform.events, ["down:100,200", "up"]);
        let again = switch_to_game(&mut w);
        w.command(Command::AutoStart(profile(simple()), 42, again.ticket));
        assert_eq!(events(&w)[0].kind, RUNNING);
        assert!(w.key(69, true));
        assert!(w.key(69, false));
        assert_eq!(w.platform.events.len(), 2);
        assert!(w.key(69, true));
        assert_eq!(w.platform.events.len(), 3);
    }
}

#[test]
fn manual_pause_or_emergency_latches_until_explicit_enable() {
    for key in [0x77, 0x7b, 0x78] {
        let mut w = worker();
        enable(&mut w, simple());
        if key == 0x78 {
            w.key(162, true);
        }
        press(&mut w, key);
        w.key(162, false);
        assert_eq!(events(&w)[0].kind, STOPPED);
        for fg in [52, 42] {
            w.platform.foreground = fg;
            w.foreground_changed();
            w.observe_foreground();
        }
        w.command(Command::AutoStart(profile(simple()), 42, w.shared.ticket()));
        assert!(events(&w).is_empty());
        enable(&mut w, simple());
        assert!(w.key(69, true));
    }
}

#[test]
fn delayed_auto_response_cannot_override_emergency_or_changed_foreground() {
    for emergency in [false, true] {
        let mut w = worker();
        let request = switch_to_game(&mut w);
        if emergency {
            press(&mut w, 0x7b);
            assert_eq!(events(&w)[0].reason, Reason::F12 as i32);
        } else {
            w.platform.foreground = 52;
        }
        w.command(Command::AutoStart(profile(simple()), 42, request.ticket));
        assert!(events(&w).is_empty());
        assert!(!w.key(69, true));
        assert!(w.platform.events.is_empty());
    }
}

#[test]
fn no_auto_start_during_recording_or_outside_game() {
    let mut w = worker();
    w.platform.game_pid = None;
    for fg in [52, 42] {
        w.platform.foreground = fg;
        w.observe_foreground();
    }
    assert!(events(&w).is_empty());
    w.platform.game_pid = Some(101);
    w.platform.foreground = 52;
    w.command(w.shared.request_capture(Capture::Point {
        hint: 42,
        request: 7,
    }));
    events(&w);
    w.platform.foreground = 42;
    w.observe_foreground();
    w.command(Command::AutoStart(profile(simple()), 42, w.shared.ticket()));
    assert!(events(&w).is_empty());
    assert!(w.mouse_button(1, true, (17, 18)));
    assert!(w.mouse_button(1, false, (17, 18)));
    w.observe_foreground();
    assert!(events(&w)
        .iter()
        .all(|e| e.kind != RUNNING && e.kind != crate::worker::GAME_FOCUSED));
}

#[test]
fn changed_window_or_monitor_cancels_hold_and_waits_for_stable_bounds() {
    for monitor in [false, true] {
        for edge in 0..4 {
            let mut w = worker_with_foreground_notifications(true);
            enable(&mut w, simple());
            assert!(w.key(69, true));
            w.foreground_changed();
            assert!(events(&w).is_empty());
            let bounds = w.platform.bounds.as_mut().unwrap();
            if monitor {
                bounds.monitor[edge] -= 10;
            } else {
                bounds.window[edge] += 10;
            }
            w.foreground_changed();
            assert_eq!(events(&w)[0].reason, Reason::GeometryChanged as i32);
            assert_eq!(w.platform.events, ["down:100,200", "up"]);
            assert!(w.key(69, false));
            assert_eq!(w.observe_foreground(), Some(ms(150)));
            w.platform.time = ms(150);
            w.platform.bounds.as_mut().unwrap().window[3] += 10;
            assert_eq!(w.observe_foreground(), Some(ms(300)));
            assert!(events(&w).is_empty());
            w.platform.time = ms(300);
            w.observe_foreground();
            let request = events(&w)[0];
            assert_eq!(request.kind, crate::worker::GAME_FOCUSED);
            w.command(Command::AutoStart(profile(simple()), 42, request.ticket));
            assert_eq!(events(&w)[0].kind, RUNNING);
            assert_eq!(w.platform.events.len(), 2);
        }
    }
}

#[test]
fn missing_geometry_cancels_delayed_click_and_emergency_cancels_rearm() {
    let mut w = worker();
    enable(
        &mut w,
        HashMap::from([(
            69,
            vec![
                action(Kind::Pulse(49), 1, 10),
                action(Kind::PulseClick, 1, 16),
                repeat(),
            ],
        )]),
    );
    assert!(w.key(69, true));
    w.platform.bounds = None;
    w.platform.time = ms(10);
    w.service();
    assert_eq!(w.platform.events, ["key-down:49", "key-up:49"]);
    assert_eq!(events(&w)[0].reason, Reason::GeometryChanged as i32);
    w.platform.time = ms(500);
    w.observe_foreground();
    assert!(events(&w).is_empty());
    press(&mut w, 0x7b);
    events(&w);
    w.platform.bounds = Some(Default::default());
    w.platform.time = ms(1000);
    w.observe_foreground();
    assert!(events(&w).is_empty());
    assert!(w.key(69, false));
}

#[test]
fn resizing_during_point_capture_discards_old_request() {
    let mut w = worker();
    w.command(w.shared.request_capture(Capture::Point {
        hint: 42,
        request: 25,
    }));
    events(&w);
    w.observe_foreground();
    assert!(w.platform.locked.is_some());
    w.platform.bounds.as_mut().unwrap().window[0] -= 1;
    w.service();
    assert_eq!(events(&w)[0].reason, Reason::CaptureCancelled as i32);
    assert!(!w.mouse_button(1, true, (1, 2)));
    assert!(!w.mouse_button(1, false, (1, 2)));
    assert!(events(&w).is_empty());
}

#[test]
fn client_change_releases_then_rebinds_the_original_plan() {
    let mut w = worker_with_foreground_notifications(true);
    let mut target = hold(250_000, 750_000);
    target.relative = true;
    let plan = HashMap::from([(69, vec![target]), (70, vec![hold(200, 300)])]);
    w.platform.bounds.as_mut().unwrap().client = [100, 50, 801, 401];
    enable(&mut w, plan.clone());
    assert!(w.key(69, true));
    assert_eq!(w.platform.events, ["down:300,350"]);
    for (client, expected) in [
        ([-900, 10, 801, 401], "down:-700,310"),
        ([0, 0, 1920, 1080], "down:480,809"),
        ([0, 0, 2560, 1440], "down:640,1079"),
        ([100, 50, 801, 401], "down:300,350"),
    ] {
        w.platform.events.clear();
        w.platform.bounds.as_mut().unwrap().client = client;
        w.foreground_changed();
        assert_eq!(events(&w)[0].reason, Reason::GeometryChanged as i32);
        assert!(w.key(69, false));
        assert_eq!(w.platform.events, ["up"]);
        w.platform.time = w.observe_foreground().unwrap();
        w.observe_foreground();
        let request = events(&w)[0];
        assert_eq!(request.kind, crate::worker::GAME_FOCUSED);
        w.command(Command::AutoStart(
            profile(plan.clone()),
            42,
            request.ticket,
        ));
        assert_eq!(events(&w)[0].kind, RUNNING);
        assert!(w.key(69, true));
        assert_eq!(w.platform.events, ["up", expected]);
    }
    assert!(w.key(70, true));
    assert_eq!(w.platform.events.last().unwrap(), "move:200,300");
}

#[test]
fn auto_start_requires_the_geometry_that_was_stable_when_requested() {
    let mut w = worker_with_foreground_notifications(true);
    enable(&mut w, simple());
    w.platform.bounds.as_mut().unwrap().client = [0, 0, 1200, 720];
    w.foreground_changed();
    events(&w);
    assert_eq!(w.observe_foreground(), Some(ms(150)));
    w.platform.time = ms(150);
    w.observe_foreground();
    let request = events(&w)[0];
    w.platform.time = ms(151);
    w.platform.bounds.as_mut().unwrap().client = [0, 0, 1600, 900];
    w.command(Command::AutoStart(profile(simple()), 42, request.ticket));
    assert!(!events(&w).iter().any(|e| e.kind == RUNNING));
    assert_eq!(w.observe_foreground(), Some(ms(301)));
    w.platform.time = ms(301);
    w.observe_foreground();
    let retry = events(&w)[0];
    assert_eq!(retry.client, [0, 0, 1600, 900]);
    w.command(Command::AutoStart(profile(simple()), 42, retry.ticket));
    assert_eq!(events(&w)[0].kind, RUNNING);
}

#[test]
fn missing_initial_client_retries_on_same_hwnd_after_settling() {
    let mut w = worker_with_foreground_notifications(true);
    w.platform.foreground = 99;
    w.observe_foreground();
    w.platform.foreground = 42;
    w.platform.bounds = None;
    assert_eq!(w.observe_foreground(), Some(ms(150)));
    assert!(events(&w).is_empty());
    w.platform.bounds = Some(Default::default());
    w.platform.time = ms(150);
    assert_eq!(w.observe_foreground(), Some(ms(300)));
    w.platform.time = ms(300);
    w.observe_foreground();
    assert_eq!(events(&w)[0].kind, crate::worker::GAME_FOCUSED);
}

#[test]
fn reject_old_hand_rect_before_any_card_or_target_output() {
    let mut w = worker();
    w.platform.bounds.as_mut().unwrap().client = [500, 0, 800, 600];
    let hand = crate::engine::Hand {
        left: 100,
        top: 400,
        right: 400,
        bottom: 530,
        count: 3,
        keys: [49, 50, 51, 0, 0],
    };
    let mut target = action(Kind::Visit((500000, 500000)), 16, 16);
    target.relative = true;
    let plan = vec![
        action(Kind::HandKey(hand), 1, 0),
        target,
        action(Kind::Return, 1, 16),
        repeat(),
    ];
    let id = w.shared.ticket();
    w.command(Command::Start(profile(HashMap::from([(90, plan)])), 42, id));
    assert_eq!(events(&w)[0].reason, Reason::OutsideGame as i32);
    assert!(!w.key(90, true));
    assert!(w.platform.events.is_empty());
}

#[test]
fn direct_record_does_not_consume_unrelated_windows_or_borders() {
    for (hit, p) in [(77, (10, 10)), (42, (0, 0)), (42, (8, 260))] {
        let mut w = worker();
        w.platform.foreground = 99;
        w.platform.bounds.as_mut().unwrap().client = [0, 20, 300, 240];
        w.command(w.shared.request_capture(Capture::Point {
            hint: 42,
            request: 9,
        }));
        w.platform.hit = Some(hit);
        assert!(!w.mouse_button(1, true, p));
        assert!(!w.mouse_button(1, false, p));
        assert!(events(&w).iter().all(|e| e.kind == STOPPED));
    }
}

// Optional CPU comparison only. No wall-clock sleeps, hooks or real input.
#[test]
#[ignore]
fn benchmark_routed_macro() {
    use crate::windows::route_input;
    use std::{cell::RefCell, time::Instant};
    for tracing in [false, true] {
        let mut w = worker();
        enable(
            &mut w,
            HashMap::from([(
                38,
                vec![
                    action(Kind::Pulse(27), 1, 50),
                    action(Kind::Pulse(27), 1, 0),
                ],
            )]),
        );
        let state = RefCell::new(Some(w));
        if tracing {
            crate::trace::control(1).unwrap();
        }
        let mut trials = Vec::new();
        for _ in 0..13 {
            let begin = Instant::now();
            for _ in 0..20000 {
                assert!(route_input(&state, 38, true, (0, 0)));
                assert!(route_input(&state, 38, false, (0, 0)));
                let mut b = state.borrow_mut();
                let w = b.as_mut().unwrap();
                w.platform.time += ms(50);
                crate::windows::service_inputs(w);
                assert_eq!(w.platform.events.len(), 4);
                w.platform.events.clear();
            }
            trials.push(begin.elapsed().as_nanos() / 20000);
        }
        trials.sort();
        println!(
            "Worker Up down+up and two simulated Esc, tracing={tracing}: median {} ns {:?}",
            trials[6], trials
        );
        crate::trace::control(0).unwrap();
    }
}

#[test]
fn automatic_errors_are_distinct_and_keep_the_error_cue() {
    let mut w = worker();
    let request = switch_to_game(&mut w);
    w.command(Command::AutoStart(
        profile(HashMap::new()),
        42,
        request.ticket,
    ));
    let event = events(&w).pop().unwrap();
    assert_eq!(
        (event.kind, event.cue, event.reason),
        (crate::worker::AUTO_ERROR, 4, Reason::Empty as i32)
    );
}

#[test]
fn occluded_hand_slot_sends_no_key_or_click() {
    let mut w = worker();
    let hand = crate::engine::Hand {
        left: 100,
        top: 400,
        right: 400,
        bottom: 530,
        count: 3,
        keys: [49, 50, 51, 0, 0],
    };
    enable(
        &mut w,
        HashMap::from([(
            81,
            vec![
                action(Kind::HandKey(hand), 1, 0),
                action(Kind::Visit((80, 70)), 16, 16),
                action(Kind::Return, 1, 16),
                repeat(),
            ],
        )]),
    );
    w.platform.cursor = Some((120, 440));
    w.platform.hit = Some(77);
    w.key(81, true);
    assert!(w.platform.events.is_empty());
    assert_eq!(events(&w)[0].reason, Reason::OutsideGame as i32);
}

#[test]
fn diagnostics_track_macro_steps_release_and_lateness_but_ignore_typing() {
    use crate::trace::control;
    let mut w = worker();
    let (tx, rx) = std::sync::mpsc::sync_channel(1);
    w.command(Command::Diagnostics(1, tx.clone()));
    assert!(rx.recv().unwrap().is_some());
    enable(
        &mut w,
        HashMap::from([(
            38,
            vec![
                action(Kind::Pulse(27), 1, 50),
                action(Kind::Pulse(27), 1, 0),
            ],
        )]),
    );
    w.command(Command::Diagnostics(3, tx));
    assert!(rx.recv().unwrap().is_none());
    let before = control(3).unwrap().len();
    assert!(!w.key(90, true));
    assert!(!w.key(90, false));
    assert_eq!(control(3).unwrap().len(), before);
    press(&mut w, 38);
    w.platform.time = ms(51);
    w.service();
    let log = control(3).unwrap();
    assert_eq!(
        log.iter()
            .filter(|e| e.code == 22 && e.sequence == 1 && e.data == [27, 2, 2, 0])
            .count(),
        2
    );
    assert!(log
        .iter()
        .any(|e| e.code == 5 && e.step == 2 && e.data == [10, 27, 0, 1000]));
    assert!(log
        .iter()
        .any(|e| e.code == 2 && e.sequence == 1 && e.data[0] == 38));
    control(0).unwrap();
}

#[test]
fn diagnostics_explain_skips_takeover_and_emergency_cancellation() {
    use crate::trace::control;
    let mut w = worker();
    control(1).unwrap();
    let mut bindings = simple();
    bindings.insert(
        38,
        vec![
            action(Kind::Pulse(27), 1, 50),
            action(Kind::Pulse(27), 1, 0),
        ],
    );
    enable(&mut w, bindings);
    w.platform.physical = Some(27);
    w.key(38, true);
    w.key(69, true);
    w.key(38, false);
    press(&mut w, 0x7b);
    let log = control(3).unwrap();
    assert!(log.iter().any(|e| e.code == 7 && e.data[1] == 27));
    assert!(log
        .iter()
        .any(|e| e.code == 4 && e.sequence == 1 && e.data[0] == 69));
    assert!(log
        .iter()
        .any(|e| e.code == 2 && e.sequence == 1 && e.data[1] == 0));
    assert!(log
        .iter()
        .any(|e| e.code == 3 && e.sequence == 2 && e.data[0] == 3));
    assert!(log
        .iter()
        .any(|e| e.code == 8 && e.data[1] == Reason::F12 as i32));
    assert!(!log.iter().any(|e| e.code == 22));
    control(0).unwrap();
}

#[test]
fn reused_handle_cannot_finish_old_geometry_retry_or_start_request() {
    for pending in [true, false] {
        let mut w = worker_with_foreground_notifications(true);
        if pending {
            let request = switch_to_game(&mut w);
            w.platform.game_pid = Some(102);
            w.command(Command::AutoStart(profile(simple()), 42, request.ticket));
        } else {
            w.platform.foreground = 52;
            w.observe_foreground();
            let bounds = w.platform.bounds.take();
            w.platform.foreground = 42;
            assert_eq!(w.observe_foreground(), Some(ms(150)));
            w.platform.game_pid = Some(102);
            w.platform.bounds = bounds;
        }
        for t in [150, 300, 450] {
            w.platform.time = ms(t);
            w.observe_foreground();
        }
        assert!(events(&w).is_empty());
        assert!(!w.key(69, true));
    }
}

#[test]
fn abandoned_diagnostic_enable_does_not_record() {
    let mut w = worker();
    let (tx, rx) = std::sync::mpsc::sync_channel(1);
    drop(rx);
    w.command(Command::Diagnostics(1, tx));
    assert!(crate::trace::control(3).is_none());
}

#[test]
fn first_desktop_click_after_exit_keeps_both_edges() {
    use crate::windows::route_input;
    use std::cell::RefCell;
    for recorded in [false, true] {
        for missed_up in [false, true] {
            let mut w = worker();
            if recorded {
                w.command(w.shared.request_capture(Capture::Point {
                    hint: 42,
                    request: 1,
                }));
                w.observe_foreground();
                assert!(w.mouse_button(1, true, (30, 40)));
                if !missed_up {
                    assert!(w.mouse_button(1, false, (30, 40)));
                }
            } else {
                enable(&mut w, simple());
                assert!(w.key(69, true));
            }
            w.platform.game_pid = None;
            w.platform.foreground = 52;
            w.platform.hit = Some(52);
            w.foreground_changed();
            w.platform.time = ms(300);
            w.service();
            w.observe_foreground();
            if !recorded {
                assert_eq!(w.platform.events, ["down:100,200", "up"]);
            }
            let state = RefCell::new(Some(w));
            let pair = [true, false].map(|down| route_input(&state, 1, down, (20, 30)));
            assert_eq!(
                pair,
                [false, false],
                "recorded={recorded} missed_up={missed_up}"
            );
        }
    }
}

#[test]
fn desktop_mouse_is_detached_on_exit_even_without_foreground_notification() {
    for notify in [true, false] {
        for holding in [true, false] {
            let mut w = worker_with_foreground_notifications(true);
            enable(&mut w, simple());
            assert!(w.platform.mouse_hook);
            if holding {
                assert!(w.key(69, true));
            }
            w.service();
            w.platform.game_pid = None;
            w.platform.foreground = 52;
            if notify {
                w.foreground_changed();
            } else {
                w.platform.time = ms(260);
            }
            w.service();
            assert!(!w.platform.mouse_hook);
            assert!(w.platform.locked.is_none());
            if holding {
                assert_eq!(w.platform.events, ["down:100,200", "up"]);
                assert!(w.key(69, false));
            }
            w.platform.foreground = 42;
            w.platform.game_pid = Some(102);
            w.observe_foreground();
            let ticket = events(&w).pop().unwrap().ticket;
            w.command(Command::AutoStart(profile(simple()), 42, ticket));
            assert_eq!(events(&w)[0].kind, RUNNING);
            assert!(w.platform.mouse_hook);
            assert!(w.key(69, true));
        }
    }
}

#[test]
fn fresh_desktop_mouse_press_must_not_inherit_a_lost_game_up() {
    for key in [2, 4, 5, 6] {
        let mut w = worker();
        enable(
            &mut w,
            HashMap::from([(key, vec![action(Kind::PulseClick, 1, 16), repeat()])]),
        );
        assert!(w.mouse_button(key, true, (100, 200)));
        w.platform.game_pid = None;
        w.platform.foreground = 52;
        w.foreground_changed();
        w.service();
        assert!(w.platform.mouse_hook); // still awaiting the original up
        assert!(!w.mouse_button(key, true, (1, 1)));
        assert!(!w.mouse_button(key, false, (1, 1)));
        w.service();
        assert!(!w.platform.mouse_hook);
    }
}

#[test]
fn mouse_hook_stays_only_until_the_real_release_or_cleanup() {
    for key in [1, 2, 4, 5, 6] {
        let mut w = worker();
        assert!(!w.platform.mouse_hook);
        let capture = if key == 1 {
            Capture::Point {
                hint: 42,
                request: 1,
            }
        } else {
            Capture::Preset
        };
        w.command(w.shared.request_capture(capture));
        w.service();
        assert!(w.platform.mouse_hook);
        assert!(w.mouse_button(key, true, (10, 10)));
        press(&mut w, 0x7b);
        w.service();
        assert!(w.platform.mouse_hook);
        assert!(w.mouse_button(key, false, (10, 10)));
        w.service();
        assert!(!w.platform.mouse_hook);
    }
    let mut w = worker();
    enable(&mut w, simple());
    w.key(69, true);
    w.platform.foreground = 0;
    w.platform.fail_mouse_up = true;
    w.foreground_changed();
    w.service();
    assert!(w.platform.mouse_hook);
    w.platform.fail_mouse_up = false;
    w.platform.time = ms(50);
    w.service();
    assert!(!w.platform.mouse_hook);
    assert_eq!(w.platform.events.last().unwrap(), "up");
}

#[test]
fn mouse_hooks_fail_closed_retry_and_trace_without_recording_desktop_clicks() {
    use crate::trace::control;
    let mut w = worker();
    w.platform.fail_hook = true;
    w.command(Command::Start(profile(simple()), 42, w.shared.ticket()));
    let fail = events(&w).pop().unwrap();
    assert_eq!(
        (fail.kind, fail.reason, fail.os_error),
        (ERROR, Reason::MouseHook as i32, 5)
    );
    assert!(!w.platform.mouse_hook && w.platform.locked.is_none());
    assert!(!w.key(69, true));
    assert!(!w.key(69, false));
    assert!(w.platform.events.is_empty());
    w.platform.fail_hook = false;
    control(1).unwrap();
    enable(&mut w, simple());
    press(&mut w, 0x7b);
    w.platform.fail_hook = true;
    assert!(w.service().is_some());
    assert!(w.platform.mouse_hook);
    w.platform.fail_hook = false;
    w.service();
    assert!(!w.platform.mouse_hook);
    assert_eq!(
        control(3)
            .unwrap()
            .iter()
            .filter(|e| e.code == 11)
            .map(|e| e.data[0])
            .collect::<Vec<_>>(),
        [1, 0]
    );
    control(0).unwrap();
}

#[test]
fn detaching_and_rearming_resamples_physical_left_without_synthetic_up() {
    let mut w = worker();
    enable(&mut w, simple());
    w.mouse_button(1, true, (1, 2));
    press(&mut w, 0x7b);
    w.service();
    assert!(!w.platform.mouse_hook);
    // Physical up while detached is intentionally invisible to KeyHold.
    enable(&mut w, simple());
    press(&mut w, 69);
    assert_eq!(w.platform.events, ["down:100,200", "up"]);
    press(&mut w, 0x7b);
    w.service();
    w.platform.physical = Some(1);
    enable(&mut w, simple());
    press(&mut w, 69);
    assert_eq!(w.platform.events, ["down:100,200", "up"]);
}

#[test]
fn lost_record_up_does_not_block_a_nested_desktop_click() {
    let mut w = worker();
    w.command(w.shared.request_capture(Capture::Point {
        hint: 42,
        request: 1,
    }));
    assert!(w.mouse_button(1, true, (100, 100)));
    let mut projection = w.hook_state();
    for down in [true, false] {
        assert!(!projection.edge(1, down));
        w.deferred_input(1, down, (1, 1), false);
    }
    w.service();
    assert!(!w.platform.mouse_hook);
}
