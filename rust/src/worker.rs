use crate::engine::{Action, Engine, Error, Key, Kind, Output, Point, Result};
use std::collections::{HashMap, VecDeque};
use std::sync::atomic::{AtomicBool, AtomicI32, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Duration;

pub(crate) const START: i32 = 1;
pub(crate) const RUNNING: i32 = 2;
pub(crate) const STOPPED: i32 = 3;
pub(crate) const ERROR: i32 = 4;
pub(crate) const POINT: i32 = 5;
pub(crate) const KEY: i32 = 6;
pub(crate) const PRESET_KEY: i32 = 7;
pub(crate) const RECORDED: i32 = 8;
pub(crate) const GAME_FOCUSED: i32 = 9;
pub(crate) const AUTO_ERROR: i32 = 10;
const CAPTURE_TIMEOUT: Duration = Duration::from_secs(15);
const MAINTENANCE: Duration = Duration::from_millis(25);
const IDLE_FOCUS_WATCHDOG: Duration = Duration::from_millis(250);

#[repr(i32)]
#[derive(Clone, Copy)]
pub(crate) enum Reason {
    SessionChanged = 5,
    Suspend = 6,
    KeyCapture = 8,
    Focus = 9,
    F8 = 10,
    F12 = 11,
    Point = 12,
    RecordReady = 13,
    PresetStop = 14,
    CaptureCancelled = 15,
    PointBinding = 16,
    Empty = 20,
    NeedsRelease = 21,
    // 22 was the physical-key conflict error in older workers.
    Mouse = 23,
    Keyboard = 24,
    DisplayChanged = 25,
    OutsideDisplay = 26,
    Foreground = 27,
    Cursor = 28,
    Thread = 29,
    OutsideGame = 30,
    GeometryChanged = 31,
    MouseHook = 32,
}

// HWND is pointer-sized; all other fields have explicit widths.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct Event {
    pub window: isize,
    pub kind: i32,
    pub reason: i32,
    pub cue: i32,
    pub ticket: i32,
    pub x: i32,
    pub y: i32,
    pub key: i32,
    pub os_error: u32,
    pub request: i32,
    pub client: [i32; 4],
}

impl Event {
    fn error(error: Error) -> Self {
        let mut event = Self {
            kind: ERROR,
            ..Self::default()
        };
        event.reason = match error {
            Error::Empty => Reason::Empty,
            Error::NeedsRelease => Reason::NeedsRelease,
            Error::MouseHook(code) => {
                event.os_error = code;
                Reason::MouseHook
            }
            Error::Mouse(code) => {
                event.os_error = code;
                Reason::Mouse
            }
            Error::Keyboard(code) => {
                event.os_error = code;
                Reason::Keyboard
            }
            Error::DisplayChanged => Reason::DisplayChanged,
            Error::OutsideDisplay((x, y)) => {
                event.x = x;
                event.y = y;
                Reason::OutsideDisplay
            }
            Error::Foreground => Reason::Foreground,
            Error::OutsideGame => Reason::OutsideGame,
            Error::GeometryChanged => Reason::GeometryChanged,
            Error::Cursor(code) => {
                event.os_error = code;
                Reason::Cursor
            }
        } as i32;
        event
    }
}

pub(crate) struct Profile {
    pub bindings: HashMap<Key, Vec<Action>>,
    pub suppress: bool,
}

pub(crate) enum Command {
    Start(Profile, isize, i32),
    AutoStart(Profile, isize, i32),
    Stop(i32, bool, i32),
    Capture(Capture, i32),
    Shortcuts(Key, Key),
    Diagnostics(
        i32,
        std::sync::mpsc::SyncSender<Option<Vec<crate::trace::Entry>>>,
    ),
}

#[derive(Default)]
struct EventQueue {
    events: VecDeque<Event>,
    window: isize,
    posted: bool,
}

#[derive(Default)]
pub(crate) struct Shared {
    events: Mutex<EventQueue>,
    pub commands: Mutex<VecDeque<Command>>,
    pub quit: AtomicBool,
    pub dead: AtomicBool,
    ticket: AtomicI32,
}

impl Shared {
    pub fn ticket(&self) -> i32 {
        self.ticket.load(Ordering::SeqCst)
    }
    pub fn invalidate(&self) -> i32 {
        self.ticket.fetch_add(1, Ordering::SeqCst).wrapping_add(1)
    }
    pub fn request_capture(&self, capture: Capture) -> Command {
        Command::Capture(capture, self.invalidate())
    }
    fn push(&self, event: Event) {
        self.events.lock().unwrap().events.push_back(event);
    }
    pub fn poll(&self) -> Option<Event> {
        let mut queue = self.events.lock().unwrap();
        let event = queue.events.pop_front();
        if queue.events.is_empty() {
            queue.posted = false;
        }
        event
    }
    pub fn set_notification_window(&self, window: isize) {
        let mut queue = self.events.lock().unwrap();
        queue.window = window;
        queue.posted = false;
    }
    // Return true only if a post failed and should be retried. Holding the queue
    // lock across the asynchronous post keeps the notification and drain ordered.
    pub fn notify(&self, post: impl FnOnce(isize) -> bool) -> bool {
        let mut queue = self.events.lock().unwrap();
        if queue.window == 0 || queue.posted || queue.events.is_empty() {
            return false;
        }
        queue.posted = post(queue.window);
        !queue.posted
    }
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub(crate) struct Geometry {
    // Physical desktop bounds, including negative origins on secondary displays.
    pub window: [i32; 4],
    pub client: [i32; 4], // screen origin, client width and height
    pub monitor: [i32; 4],
}

pub(crate) fn inside_client([left, top, width, height]: [i32; 4], (x, y): Point) -> bool {
    width > 1
        && height > 1
        && (0..i64::from(width)).contains(&(i64::from(x) - i64::from(left)))
        && (0..i64::from(height)).contains(&(i64::from(y) - i64::from(top)))
}

// Bind a fresh copy of the numeric plan to the same client area that guards
// every output. A resize discards the plan, never re-scales rounded pixels.
fn resolve_action(action: &mut Action, client: [i32; 4]) -> Result<()> {
    if !action.relative {
        return Ok(());
    }
    fn axis(origin: i32, size: i32, value: i32) -> Result<i32> {
        if size < 2 || !(0..=1_000_000).contains(&value) {
            return Err(Error::OutsideGame);
        }
        let delta = (i64::from(size - 1) * i64::from(value) + 500_000) / 1_000_000;
        origin.checked_add(delta as i32).ok_or(Error::OutsideGame)
    }
    let pixel = |(x, y): Point| -> Result<Point> {
        Ok((
            axis(client[0], client[2], x)?,
            axis(client[1], client[3], y)?,
        ))
    };
    match &mut action.kind {
        Kind::Click(p) | Kind::Hold(p) | Kind::Move(p) | Kind::Visit(p) | Kind::Position(p) => {
            *p = pixel(*p)?
        }
        Kind::HandKey(hand) => {
            (hand.left, hand.top) = pixel((hand.left, hand.top))?;
            (hand.right, hand.bottom) = pixel((hand.right, hand.bottom))?;
            if !hand.valid() {
                return Err(Error::OutsideGame);
            }
        }
        _ => return Err(Error::OutsideGame),
    }
    action.relative = false;
    Ok(())
}

const RESIZE_SETTLE: Duration = Duration::from_millis(150);

struct Resize {
    hwnd: isize,
    pid: u32,
    bounds: Option<Geometry>,
    due: Duration,
}

const MOUSE_BUTTONS: [Key; 5] = [1, 2, 4, 5, 6];

pub(crate) trait Platform: Output {
    // Only the message pump changes hook lifetime. Return true on a transition.
    fn set_mouse_hook(&mut self, enabled: bool) -> Result<bool>;
    fn locked_geometry(&self) -> Option<Geometry>;
    fn pid(&self, window: isize) -> u32;
    fn geometry(&self, window: isize) -> Option<Geometry>;
    fn foreground(&self) -> isize;
    // Resolve the process image only in a queued start command, never in a hook.
    fn is_game(&self, window: isize) -> bool;
    fn lock_game(&mut self, window: isize) -> Result<()>;
    fn unlock_game(&mut self);
    fn own_window(&self, window: isize) -> bool;
    fn window_at(&self, point: Point) -> isize;
    fn validate_point(&self, point: Point) -> Result<()>;
}

#[derive(Clone, Copy)]
pub(crate) enum Capture {
    Key,
    Preset,
    BindPoint,
    Point { request: i32, hint: isize },
}

#[derive(Clone, Copy, PartialEq)]
enum Shortcut {
    Reserved,
    Stop,
    Record,
    Cancel,
    Preset,
    Capture,
}

// Shared by the live worker and the synchronous hook decision. The hook must
// answer Windows before SendInput returns, but must never run a macro recursively.
fn shortcut(
    key: Key,
    mods: usize,
    stop: Key,
    record: Key,
    capture: Option<Capture>,
    supported: bool,
) -> Option<Shortcut> {
    use crate::engine::matches_chord;
    if matches!(key, 0x75 | 0x77 | 0x7b) {
        Some(Shortcut::Reserved)
    } else if matches_chord(stop, key, mods) {
        Some(Shortcut::Stop)
    } else if matches!(capture, Some(Capture::Preset))
        && !matches!(key, 16..=18 | 91 | 92 | 160..=165)
    {
        Some(Shortcut::Preset)
    } else if key == 27 && matches!(capture, Some(Capture::Point { .. } | Capture::BindPoint)) {
        Some(Shortcut::Cancel)
    } else if record != 0 && matches_chord(record, key, mods) {
        Some(Shortcut::Record)
    } else if supported && matches!(capture, Some(Capture::Key | Capture::BindPoint)) {
        Some(Shortcut::Capture)
    } else {
        None
    }
}

#[cfg(windows)]
pub(crate) struct HookState {
    enabled: bool,
    keys: crate::engine::Interception,
    control_down: [bool; 256],
    control_blocked: [bool; 256],
    supported: [bool; 256],
    capture: Option<Capture>,
    stop: Key,
    record: Key,
}

#[cfg(windows)]
impl HookState {
    // Project the physical edges in arrival order, including modifiers and the
    // outer press. Do not overwrite a nested up when the outer call returns.
    pub fn edge(&mut self, key: Key, down: bool) -> bool {
        if down && (key == 1 || (!self.enabled && matches!(key, 2 | 4..=6))) {
            self.control_blocked[key] = false;
            self.control_down[key] = false;
            self.keys.blocked[key] = false;
            self.keys.down[key] = false;
        }
        let held = std::mem::replace(&mut self.control_down[key], down);
        let was_down = std::mem::replace(&mut self.keys.down[key], down);
        if !down {
            return std::mem::take(&mut self.control_blocked[key])
                | std::mem::take(&mut self.keys.blocked[key]);
        }
        if held || was_down {
            return self.control_blocked[key] || self.keys.blocked[key];
        }
        let mods = crate::engine::modifiers(&self.keys.down);
        if key == 1 {
            // A nested callback cannot validate the hit while the worker is
            // borrowed. Pass the pair through rather than stealing a click.
            return false;
        } else if shortcut(
            key,
            mods,
            self.stop,
            self.record,
            self.capture,
            self.supported[key],
        )
        .is_some()
        {
            self.control_blocked[key] = true;
            self.capture = None;
            self.keys.bindings = None;
        } else {
            self.keys.blocked[key] = self.keys.bindings.as_ref().is_some_and(|bindings| {
                bindings
                    .keys()
                    .any(|&id| crate::engine::matches_chord(id, key, mods))
            });
        }
        self.control_blocked[key] || self.keys.blocked[key]
    }
}

pub(crate) struct Worker<P> {
    pub platform: P,
    pub shared: Arc<Shared>,
    engine: Engine,
    supported: [bool; 256],
    control_down: [bool; 256],
    control_swallowed: [bool; 256],
    capture: Option<Capture>,
    capture_ticket: i32,
    capture_deadline: Option<Duration>,
    record_swallowed: bool,
    stop_chord: Key,
    record_chord: Key,
    reported_running: bool,
    foreground_notifications: bool,
    last_maintenance: Option<Duration>,
    suspected_release: Option<Key>,
    observed_window: isize,
    manually_paused: bool,
    resizing: Option<Resize>,
    recording_window: Option<isize>,
    record_target: Option<(isize, u32)>,
    auto_request: Option<(i32, u32, Geometry)>,
}

impl<P: Platform> Worker<P> {
    pub fn new(
        platform: P,
        supported: [bool; 256],
        shared: Arc<Shared>,
        foreground_notifications: bool,
    ) -> Self {
        let mut engine = Engine::new();
        let mut control_down = [false; 256];
        for (key, down) in control_down.iter_mut().enumerate().skip(1) {
            *down = platform.is_down(key);
            if *down {
                engine.mark_down(key);
            }
        }
        Self {
            // Opening the configuration window never arms an existing foreground app.
            observed_window: platform.foreground(),
            manually_paused: false,
            resizing: None,
            recording_window: None,
            record_target: None,
            auto_request: None,
            platform,
            shared,
            engine,
            supported,
            control_down,
            control_swallowed: [false; 256],
            capture: None,
            capture_ticket: 0,
            capture_deadline: None,
            record_swallowed: false,
            stop_chord: 0x178,
            record_chord: 0x179,
            reported_running: false,
            foreground_notifications,
            last_maintenance: None,
            suspected_release: None,
        }
    }

    #[cfg(windows)]
    pub fn hook_state(&self) -> HookState {
        let mut state = HookState {
            enabled: self.engine.enabled,
            keys: self.engine.interception(),
            control_down: self.control_down,
            control_blocked: self.control_swallowed,
            supported: self.supported,
            capture: self.capture,
            stop: self.stop_chord,
            record: self.record_chord,
        };
        state.control_down[1] = self.record_swallowed;
        state.control_blocked[1] = self.record_swallowed;
        state
    }

    fn report(&mut self, mut event: Event, emergency: bool) {
        event.cue = match event.kind {
            RUNNING if !std::mem::replace(&mut self.reported_running, true) => 1,
            STOPPED => {
                let was_running = std::mem::take(&mut self.reported_running);
                if emergency {
                    3
                } else if was_running {
                    2
                } else {
                    0
                }
            }
            ERROR | AUTO_ERROR => {
                self.reported_running = false;
                4
            }
            _ => 0,
        };
        crate::trace::event(
            8,
            [
                event.kind,
                event.reason,
                event.os_error as i32,
                event.ticket,
            ],
        );
        self.shared.push(event);
    }

    fn cancel_capture(&mut self) {
        self.record_target = None;
        if self.recording_window.take().is_some() {
            self.platform.unlock_game();
        }
        self.capture = None;
        self.capture_deadline = None;
    }

    fn arm_mouse(&mut self) -> Result<()> {
        if self.platform.set_mouse_hook(true)? {
            // A physical drag may have started or ended while detached.
            for key in MOUSE_BUTTONS {
                self.engine.reset_mouse_button(key);
                self.control_down[key] = self.platform.is_down(key);
                if self.control_down[key] {
                    self.engine.mark_down(key);
                }
            }
            crate::trace::event(11, [1, 0, 0, 0]);
        }
        Ok(())
    }

    pub fn needs_mouse_hook(&self) -> bool {
        self.engine.enabled
            || self.engine.needs_release()
            || matches!(self.capture, Some(Capture::Point { .. } | Capture::Preset))
            || self.record_swallowed
            || MOUSE_BUTTONS
                .iter()
                .any(|&k| self.control_swallowed[k] || self.engine.swallowed(k))
    }

    fn begin_capture(&mut self, capture: Capture, ticket: i32) -> Result<()> {
        // Low-level hotkeys can run before previously queued commands are drained.
        if ticket != self.shared.ticket() {
            return Ok(());
        }
        let reason = match capture {
            Capture::Point { .. } => Reason::RecordReady,
            Capture::BindPoint => Reason::PointBinding,
            _ => Reason::KeyCapture,
        };
        self.stop_at(reason as i32, false, ticket)?;
        if matches!(capture, Capture::Point { .. } | Capture::Preset) {
            self.arm_mouse()?;
        }
        self.capture = Some(capture);
        if let Capture::Point { hint, .. } = capture {
            self.observed_window = 0;
            let fg = self.platform.foreground();
            let target = if self.platform.own_window(fg) {
                hint
            } else {
                fg
            };
            // The UI hint is untrusted. Resolve the executable here in the
            // command pump, never in a low-level mouse callback.
            let pid = self.platform.pid(target);
            if target != 0 && pid != 0 && self.platform.is_game(target) {
                self.record_target = Some((target, pid));
            }
        }
        self.capture_ticket = ticket;
        self.capture_deadline = Some(self.platform.now() + CAPTURE_TIMEOUT);
        Ok(())
    }

    fn stop(&mut self, reason: i32, emergency: bool) -> Result<()> {
        self.stop_at(reason, emergency, self.shared.ticket())
    }

    fn stop_at(&mut self, reason: i32, emergency: bool, ticket: i32) -> Result<()> {
        if emergency
            || [Reason::F8, Reason::SessionChanged, Reason::Suspend]
                .iter()
                .any(|r| *r as i32 == reason)
        {
            self.manually_paused = true;
        }
        self.auto_request = None;
        self.resizing = None;
        if reason == Reason::GeometryChanged as i32 {
            let hwnd = self.platform.foreground();
            self.resizing = Some(Resize {
                hwnd,
                pid: self.platform.pid(hwnd),
                bounds: self.platform.geometry(hwnd),
                due: self.platform.now() + RESIZE_SETTLE,
            });
            self.observed_window = 0;
        } else if reason == Reason::Focus as i32 {
            self.observed_window = 0;
        } else {
            self.observed_window = self.platform.foreground();
        }
        self.cancel_capture();
        self.platform.unlock_game();
        self.engine.stop(&mut self.platform)?;
        self.report(
            Event {
                kind: STOPPED,
                reason,
                ticket,
                ..Event::default()
            },
            emergency,
        );
        Ok(())
    }

    fn fail(&mut self, error: Error) {
        self.fail_command(error, false);
    }

    fn fail_command(&mut self, mut error: Error, automatic: bool) {
        if error == Error::GeometryChanged && (self.reported_running || automatic) {
            self.shared.invalidate();
            match self.stop(Reason::GeometryChanged as i32, false) {
                Ok(()) => return,
                Err(cleanup) => error = cleanup,
            }
        }
        if error == Error::Foreground && self.reported_running {
            // A rapid switch away and back can happen during one zero-gap sequence.
            self.observed_window = 0;
        }
        self.shared.invalidate();
        self.cancel_capture();
        self.platform.unlock_game();
        let _ = self.engine.stop(&mut self.platform);
        let mut event = Event::error(error);
        if automatic {
            event.kind = AUTO_ERROR;
        }
        event.ticket = self.shared.ticket();
        self.report(event, false);
    }

    pub fn thread_failed(&mut self, os_error: u32) {
        self.shared.invalidate();
        self.cancel_capture();
        self.platform.unlock_game();
        let _ = self.engine.stop(&mut self.platform);
        self.report(
            Event {
                kind: ERROR,
                reason: Reason::Thread as i32,
                ticket: self.shared.ticket(),
                os_error,
                ..Event::default()
            },
            false,
        );
    }

    fn start(
        &mut self,
        mut profile: Profile,
        target: isize,
        ticket: i32,
        expected: Option<(u32, Geometry)>,
    ) -> Result<()> {
        if self.shared.ticket() != ticket {
            return Ok(());
        }
        self.cancel_capture();
        self.platform.unlock_game();
        self.engine.stop(&mut self.platform)?;
        if target == 0 || self.platform.own_window(target) || self.platform.foreground() != target {
            return Err(Error::Foreground);
        }
        self.platform.lock_game(target)?;
        let geometry = self
            .platform
            .locked_geometry()
            .ok_or(Error::GeometryChanged)?;
        if let Some((pid, bounds)) = expected {
            if self.platform.pid(target) != pid {
                return Err(Error::Foreground);
            }
            if geometry != bounds {
                return Err(Error::GeometryChanged);
            }
        }
        let client = geometry.client;
        for actions in profile.bindings.values_mut() {
            for action in actions {
                resolve_action(action, client)?;
                match action.kind {
                    Kind::Position(p)
                    | Kind::Visit(p)
                    | Kind::Hold(p)
                    | Kind::Click(p)
                    | Kind::Move(p) => self.platform.validate_point(p)?,
                    Kind::HandKey(hand) => {
                        if !inside_client(client, (hand.left, hand.top))
                            || !inside_client(client, (hand.right, hand.bottom))
                        {
                            return Err(Error::OutsideGame);
                        }
                        self.platform.validate_point((hand.left, hand.top))?;
                        self.platform.validate_point((hand.right, hand.bottom))?;
                    }
                    _ => {}
                }
            }
        }
        self.engine
            .configure(&mut self.platform, profile.bindings, profile.suppress)?;
        self.arm_mouse()?;
        for key in 1..256 {
            if self.platform.is_down(key) {
                self.engine.mark_down(key);
            }
        }
        if self.shared.ticket() != ticket {
            self.platform.unlock_game();
            return Ok(());
        }
        self.platform.check_target(None)?;
        self.engine.start()?;
        self.resizing = None;
        self.observed_window = target;
        self.manually_paused = false;
        self.report(
            Event {
                kind: RUNNING,
                client,
                window: target,
                ticket,
                ..Event::default()
            },
            false,
        );
        Ok(())
    }

    pub fn command(&mut self, command: Command) {
        let automatic = matches!(command, Command::AutoStart(..));
        let result = match command {
            Command::Start(profile, target, ticket) => self.start(profile, target, ticket, None),
            Command::AutoStart(profile, target, ticket) => {
                if self.resizing.is_some()
                    || self.manually_paused
                    || self.engine.enabled
                    || self.capture.is_some()
                    || self.engine.needs_release()
                    || self.observed_window != target
                    || self.platform.foreground() != target
                {
                    return;
                }
                let Some((id, pid, bounds)) = self.auto_request else {
                    return;
                };
                if id != ticket || self.shared.ticket() != ticket {
                    return;
                }
                self.auto_request = None;
                if pid == 0 || self.platform.pid(target) != pid {
                    return;
                }
                self.start(profile, target, ticket, Some((pid, bounds)))
            }
            Command::Stop(reason, confirm, ticket) => self.stop_at(reason, confirm, ticket),
            Command::Diagnostics(op, reply) => {
                let result = if self.engine.enabled || self.engine.needs_release() {
                    None
                } else {
                    crate::trace::control(op)
                };
                // A timed-out enable must not leave an invisible recording running.
                if reply.send(result).is_err() && op == 1 {
                    crate::trace::control(0);
                }
                return;
            }
            Command::Shortcuts(stop, record) => {
                self.stop_chord = stop;
                self.record_chord = record;
                Ok(())
            }
            Command::Capture(capture, ticket) => self.begin_capture(capture, ticket),
        };
        if let Err(error) = result {
            self.fail_command(error, automatic);
        }
    }

    fn check_focus(&mut self) -> Result<()> {
        if self.engine.enabled {
            if let Err(error) = self.platform.check_target(None) {
                self.shared.invalidate();
                let reason = if error == Error::GeometryChanged {
                    Reason::GeometryChanged
                } else {
                    Reason::Focus
                };
                self.stop(reason as i32, false)?;
            }
        }
        Ok(())
    }

    pub fn foreground_changed(&mut self) {
        if let Err(error) = self.check_focus() {
            self.fail(error);
        }
    }

    // Called by the message pump, never by an input hook. Ask the UI for a
    // fresh validated profile once per transition, not for each key or timer.
    pub fn observe_foreground(&mut self) -> Option<Duration> {
        if matches!(self.capture, Some(Capture::Point { .. })) {
            // Only bind a pending point capture once the game has focus. The
            // toolbar also supports a direct first click from the config UI.
            let fg = self.platform.foreground();
            if self.recording_window.is_none() && fg != self.observed_window {
                self.observed_window = fg;
                if fg != 0 && !self.platform.own_window(fg) && self.platform.is_game(fg) {
                    if self.platform.lock_game(fg).is_ok() {
                        self.record_target = Some((fg, self.platform.pid(fg)));
                        self.recording_window = Some(fg);
                    } else {
                        self.platform.unlock_game();
                    }
                }
            }
            return Some(self.platform.now() + IDLE_FOCUS_WATCHDOG);
        }
        if self.engine.enabled
            || self.manually_paused
            || self.capture.is_some()
            || self.engine.needs_release()
        {
            return None;
        }
        let fg = self.platform.foreground();
        if let Some(resize) = self.resizing.as_mut() {
            if fg == resize.hwnd && (resize.pid == 0 || self.platform.pid(fg) != resize.pid) {
                // Never carry a pending retry over to a reused handle.
                self.observed_window = fg;
            } else if fg == resize.hwnd {
                let now = self.platform.now();
                let bounds = self.platform.geometry(fg);
                if bounds.is_none() || bounds != resize.bounds {
                    resize.bounds = bounds;
                    resize.due = now + RESIZE_SETTLE;
                }
                if now < resize.due {
                    return Some(resize.due);
                }
            }
            self.resizing = None;
        }
        if fg != self.observed_window {
            self.observed_window = fg;
            self.auto_request = None;
            let ticket = self.shared.ticket();
            if fg != 0
                && !self.platform.own_window(fg)
                && self.platform.is_game(fg)
                && self.platform.foreground() == fg
                && self.shared.ticket() == ticket
            {
                let Some(bounds) = self.platform.geometry(fg) else {
                    self.observed_window = 0;
                    let due = self.platform.now() + RESIZE_SETTLE;
                    self.resizing = Some(Resize {
                        hwnd: fg,
                        pid: self.platform.pid(fg),
                        bounds: None,
                        due,
                    });
                    return Some(due);
                };
                self.auto_request = Some((ticket, self.platform.pid(fg), bounds));
                crate::trace::event(9, [GAME_FOCUSED, ticket, 0, 0]);
                self.shared.push(Event {
                    kind: GAME_FOCUSED,
                    client: bounds.client,
                    window: fg,
                    ticket,
                    ..Event::default()
                });
            }
        }
        (!self.foreground_notifications).then(|| self.platform.now() + IDLE_FOCUS_WATCHDOG)
    }

    fn maintenance_deadline(&self) -> Option<Duration> {
        let needs_release = self.engine.needs_release();
        if !self.engine.enabled && !needs_release {
            return None;
        }
        // Keep the faster fallback while a sequence or owned input is active.
        let interval = if self.foreground_notifications
            && !needs_release
            && self.engine.deadline().is_none()
        {
            IDLE_FOCUS_WATCHDOG
        } else {
            MAINTENANCE
        };
        Some(
            self.last_maintenance
                .map_or(Duration::ZERO, |at| at + interval),
        )
    }

    fn expire_capture(&mut self) {
        // A UI cancellation invalidates the capture before its Stop reaches us.
        if self.capture.is_some() && self.capture_ticket != self.shared.ticket() {
            self.cancel_capture();
            return;
        }
        if self.recording_window.is_some() && self.platform.check_target(None).is_err() {
            if let Err(error) =
                self.stop_at(Reason::CaptureCancelled as i32, false, self.capture_ticket)
            {
                self.fail(error);
            }
            return;
        }
        if self
            .capture_deadline
            .is_some_and(|at| self.platform.now() >= at)
        {
            if let Err(err) =
                self.stop_at(Reason::CaptureCancelled as i32, false, self.capture_ticket)
            {
                self.fail(err);
            }
        }
    }

    fn check_loop_release(&mut self) {
        let missing = self
            .engine
            .passthrough_loop_key()
            .filter(|&key| !self.platform.is_down(key));
        // Wait for two maintenance samples: the hook can run before Windows
        // updates the asynchronous state. A real edge always takes precedence.
        if let Some(key) = missing.filter(|&key| self.suspected_release == Some(key)) {
            crate::trace::event(10, [key as i32, 0, 0, 0]);
            self.key(key, false);
        } else {
            self.suspected_release = missing;
        }
    }

    // Return the next deadline after processing any work that is already due.
    pub fn service(&mut self) -> Option<Duration> {
        self.expire_capture();
        let now = self.platform.now();
        let was_enabled = self.engine.enabled;
        let maintenance = self.maintenance_deadline().is_some_and(|at| now >= at);
        let due = self.engine.deadline().is_some_and(|at| now >= at);
        if maintenance {
            self.last_maintenance = Some(now);
            self.check_loop_release();
        }
        if maintenance || due {
            if was_enabled {
                if let Err(error) = self
                    .check_focus()
                    .and_then(|()| self.engine.advance(&mut self.platform))
                {
                    self.fail(error);
                }
            } else {
                // Keep retrying failed releases without repeating the error event.
                let _ = self.engine.stop(&mut self.platform);
            }
        }
        // Never remove a hook inside its callback. Keep it until swallowed downs
        // receive their matching ups and any program-owned releases succeed.
        let mut maintenance = self.maintenance_deadline();
        if !self.needs_mouse_hook() && !self.platform.input_pending() {
            match self.platform.set_mouse_hook(false) {
                Ok(true) => crate::trace::event(11, [0, 0, 0, 0]),
                Ok(false) => (),
                Err(_) => maintenance = Some(now + MAINTENANCE),
            }
        }
        if maintenance.is_none() {
            self.last_maintenance = None;
        }
        self.engine
            .deadline()
            .into_iter()
            .chain(maintenance)
            .chain(self.capture_deadline)
            .min()
    }

    pub fn action_deadline(&self) -> Option<Duration> {
        self.engine.deadline()
    }

    // Windows already received the nested hook's answer. A focus change,
    // capture cancellation or reconfiguration can change the policy before
    // dispatch. Never claim a passed-through down under a new binding, or
    // let a swallowed press lose its matching up when a stop wins the race.
    #[cfg(windows)]
    pub fn deferred_input(&mut self, key: Key, down: bool, point: Point, blocked: bool) {
        if down && !blocked && (key == 1 || self.hook_state().edge(key, true)) {
            if key == 1 {
                self.record_swallowed = false;
                self.engine.physical_left(true);
            } else {
                self.control_down[key] = true;
                self.engine.mark_down(key);
            }
            return;
        }
        let actual = self.mouse_button(key, down, point);
        if down && blocked && !actual {
            if key == 1 {
                self.record_swallowed = true;
            } else {
                self.control_swallowed[key] = true;
            }
        }
    }

    pub fn mouse_button(&mut self, key: Key, down: bool, point: Point) -> bool {
        if key != 1 {
            // Mouse buttons have no keyboard-style repeat on the desktop.
            // A lost game up must not eat the next independent click.
            if down
                && matches!(key, 2 | 4..=6)
                && (self.engine.swallowed(key) || self.control_swallowed[key])
            {
                self.foreground_changed();
                if !self.engine.enabled {
                    self.control_swallowed[key] = false;
                    self.control_down[key] = false;
                    self.engine.reset_mouse_button(key);
                }
            }
            return self.key(key, down);
        }
        if !down {
            if std::mem::take(&mut self.record_swallowed) {
                return true;
            }
            self.engine.physical_left(false);
            return false;
        }
        // Any new physical left down starts a new pair, even if the recording
        // window vanished before the previous up reached the hook.
        self.record_swallowed = false;
        self.expire_capture();
        let Some(Capture::Point { request, .. }) = self.capture else {
            self.engine.physical_left(true);
            self.foreground_changed();
            return false;
        };
        let current = self.platform.foreground();
        let hit = self.platform.window_at(point);
        let client = self.record_target.and_then(|(target, pid)| {
            if hit != target
                || current == 0
                || (current != target && !self.platform.own_window(current))
                || self.platform.pid(hit) != pid
            {
                return None;
            }
            let area = self.platform.geometry(hit)?.client;
            inside_client(area, point).then_some(area)
        });
        let Some(client) = client else {
            self.engine.physical_left(true);
            if let Err(err) =
                self.stop_at(Reason::CaptureCancelled as i32, false, self.capture_ticket)
            {
                self.fail(err);
            }
            return false;
        };
        self.record_swallowed = true;
        crate::trace::event(9, [RECORDED, self.capture_ticket, 0, 0]);
        if let Err(err) = self.stop_at(Reason::Point as i32, false, self.capture_ticket) {
            self.fail(err);
        } else {
            self.shared.push(Event {
                kind: RECORDED,
                window: hit,
                client,
                ticket: self.capture_ticket,
                request,
                x: point.0,
                y: point.1,
                ..Event::default()
            });
        }
        true
    }

    pub fn key(&mut self, key: Key, down: bool) -> bool {
        if key >= 256 {
            return false;
        }
        if self.suspected_release == Some(key) {
            self.suspected_release = None;
        }
        self.expire_capture();
        let first = down && !std::mem::replace(&mut self.control_down[key], true);
        let mut block = if down {
            self.control_swallowed[key]
        } else {
            self.control_down[key] = false;
            std::mem::take(&mut self.control_swallowed[key])
        };
        let swallowed = self.engine.swallowed(key);
        let mods = self.engine.modifiers();
        let action = shortcut(
            key,
            mods,
            self.stop_chord,
            self.record_chord,
            self.capture,
            self.supported[key],
        );
        let result = if action == Some(Shortcut::Reserved) {
            if down {
                block = true;
                self.control_swallowed[key] = true;
            }
            if first {
                self.control(key)
            } else {
                Ok(())
            }
        } else if first && action == Some(Shortcut::Preset) {
            self.cancel_capture();
            self.control_swallowed[key] = true;
            self.engine.mark_down(key);
            self.shared.push(Event {
                kind: PRESET_KEY,
                ticket: self.capture_ticket,
                key: key as i32,
                x: mods as i32,
                ..Event::default()
            });
            block = true;
            Ok(())
        } else if first
            && matches!(
                action,
                Some(Shortcut::Stop | Shortcut::Record | Shortcut::Cancel)
            )
        {
            self.control_swallowed[key] = true;
            self.engine.mark_down(key);
            block = true;
            if action == Some(Shortcut::Stop) {
                self.shared.invalidate();
                self.stop(Reason::PresetStop as i32, true)
            } else if action == Some(Shortcut::Cancel) {
                self.shared.invalidate();
                self.stop(Reason::CaptureCancelled as i32, false)
            } else {
                self.capture_cursor()
            }
        } else if first && action == Some(Shortcut::Capture) {
            let binding = matches!(self.capture, Some(Capture::BindPoint));
            self.cancel_capture();
            self.control_swallowed[key] = true;
            self.engine.mark_down(key);
            self.shared.push(Event {
                kind: KEY,
                ticket: self.capture_ticket,
                reason: if binding {
                    Reason::PointBinding as i32
                } else {
                    0
                },
                key: key as i32,
                ..Event::default()
            });
            block = true;
            Ok(())
        } else {
            // Key-up can restore a cursor too. Always clear its paired interception,
            // even if stopping on focus loss encounters an output error.
            let focus = self.check_focus();
            if down && focus.is_err() {
                focus
            } else {
                let input = self.engine.key_event(&mut self.platform, key, down);
                focus.and(input.map(|swallow| block |= swallow))
            }
        };
        if let Err(error) = result {
            block |= swallowed || self.engine.swallowed(key);
            self.fail(error);
        }
        block
    }

    fn control(&mut self, key: Key) -> Result<()> {
        self.cancel_capture();
        match key {
            0x77 if !self.engine.enabled => {
                let ticket = self.shared.invalidate();
                crate::trace::event(8, [START, Reason::F8 as i32, 0, ticket]);
                self.shared.push(Event {
                    kind: START,
                    window: self.platform.foreground(),
                    ticket,
                    ..Event::default()
                });
                Ok(())
            }
            0x77 => {
                self.shared.invalidate();
                self.stop(Reason::F8 as i32, false)
            }
            0x7b => {
                self.shared.invalidate();
                self.stop(Reason::F12 as i32, true)
            }
            _ => self.capture_cursor(),
        }
    }

    // F6 and the configurable record shortcut sample immediately. Report
    // pause first so the UI keeps the point confirmation as its final status.
    fn capture_cursor(&mut self) -> Result<()> {
        self.shared.invalidate();
        let window = self.platform.foreground();
        let client = self
            .platform
            .geometry(window)
            .map(|g| g.client)
            .unwrap_or_default();
        let cursor = self.platform.cursor();
        self.stop(Reason::Point as i32, false)?;
        let (x, y) = cursor?;
        crate::trace::event(9, [POINT, self.shared.ticket(), 0, 0]);
        self.shared.push(Event {
            kind: POINT,
            window,
            client,
            x,
            y,
            ..Event::default()
        });
        Ok(())
    }

    pub fn shutdown(&mut self) {
        if self.engine.stop(&mut self.platform).is_err() {
            let _ = self.engine.stop(&mut self.platform);
        }
        let _ = self.platform.set_mouse_hook(false);
    }
}

#[cfg(test)]
mod client_tests {
    use super::*;
    use crate::engine::Hand;

    fn resolve(kind: Kind, client: [i32; 4]) -> Result<Kind> {
        let mut a = Action {
            kind,
            relative: true,
            duration: 1,
            gap: 0,
        };
        resolve_action(&mut a, client)?;
        assert!(!a.relative);
        Ok(a.kind)
    }

    #[test]
    fn every_target_uses_first_and_last_client_pixels() {
        let client = [-1920, 80, 1920, 1080];
        for kind in [
            Kind::Move,
            Kind::Click,
            Kind::Hold,
            Kind::Position,
            Kind::Visit,
        ] {
            for (unit, pixel) in [
                ((0, 0), (-1920, 80)),
                ((1_000_000, 1_000_000), (-1, 1159)),
                ((500_000, 500_000), (-960, 620)),
            ] {
                assert_eq!(resolve(kind(unit), client), Ok(kind(pixel)));
                assert!(inside_client(client, pixel));
            }
            assert!(resolve(kind((0, -1)), client).is_err());
            assert!(resolve(kind((1_000_001, 0)), client).is_err());
            assert!(resolve(kind((0, 0)), [0, 0, 1, 100]).is_err());
        }
        assert!(!inside_client(client, (0, 80)));
        assert!(!inside_client(client, (-1920, 1160)));
        assert!(!inside_client(client, (-10, 79)));
    }

    #[test]
    fn hand_bounds_scale_and_reject_collapsed_slots() {
        let hand = Hand {
            left: 100_000,
            top: 700_000,
            right: 400_000,
            bottom: 900_000,
            count: 3,
            keys: [49, 50, 51, 0, 0],
        };
        assert_eq!(
            resolve(Kind::HandKey(hand), [-700, 10, 1001, 501]),
            Ok(Kind::HandKey(Hand {
                left: -600,
                top: 360,
                right: -300,
                bottom: 460,
                ..hand
            }))
        );
        assert!(resolve(Kind::HandKey(hand), [0, 0, 5, 50]).is_err());
    }
}
