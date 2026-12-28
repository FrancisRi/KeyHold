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
const CAPTURE_TIMEOUT: Duration = Duration::from_secs(15);
const MAINTENANCE: Duration = Duration::from_millis(25);
const IDLE_FOCUS_WATCHDOG: Duration = Duration::from_millis(250);

#[repr(i32)]
#[derive(Clone, Copy)]
pub(crate) enum Reason {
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
    pub pause_on_focus_loss: bool,
}

pub(crate) enum Command {
    Start(Profile, isize, i32),
    Stop(i32, bool, i32),
    Capture(Capture, i32),
    Shortcuts(Key, Key),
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

pub(crate) trait Platform: Output {
    fn foreground(&self) -> isize;
    fn own_window(&self, window: isize) -> bool;
    fn window_at(&self, point: Point) -> isize;
    fn validate_point(&self, point: Point) -> Result<()>;
}

#[derive(Clone, Copy)]
pub(crate) enum Capture {
    Key,
    Preset,
    BindPoint,
    Point { request: i32 },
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
            if matches!(self.capture, Some(Capture::Point { .. })) {
                self.capture = None;
                self.control_blocked[key] = true;
            }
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
    target: isize,
    pause_on_focus_loss: bool,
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
            platform,
            shared,
            engine,
            supported,
            control_down,
            control_swallowed: [false; 256],
            target: 0,
            pause_on_focus_loss: true,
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
            ERROR => {
                self.reported_running = false;
                4
            }
            _ => 0,
        };
        self.shared.push(event);
    }

    fn cancel_capture(&mut self) {
        self.capture = None;
        self.capture_deadline = None;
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
        self.capture = Some(capture);
        self.capture_ticket = ticket;
        self.capture_deadline = Some(self.platform.now() + CAPTURE_TIMEOUT);
        Ok(())
    }

    fn stop(&mut self, reason: i32, emergency: bool) -> Result<()> {
        self.stop_at(reason, emergency, self.shared.ticket())
    }

    fn stop_at(&mut self, reason: i32, emergency: bool, ticket: i32) -> Result<()> {
        self.cancel_capture();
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
        self.shared.invalidate();
        self.cancel_capture();
        let _ = self.engine.stop(&mut self.platform);
        let mut event = Event::error(error);
        event.ticket = self.shared.ticket();
        self.report(event, false);
    }

    pub fn thread_failed(&mut self, os_error: u32) {
        self.shared.invalidate();
        self.cancel_capture();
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

    fn start(&mut self, profile: Profile, target: isize, ticket: i32) -> Result<()> {
        if self.shared.ticket() != ticket {
            return Ok(());
        }
        self.cancel_capture();
        self.engine.stop(&mut self.platform)?;
        if target == 0 || self.platform.own_window(target) || self.platform.foreground() != target {
            return Err(Error::Foreground);
        }
        for actions in profile.bindings.values() {
            for action in actions {
                match action.kind {
                    Kind::Position(p)
                    | Kind::Visit(p)
                    | Kind::Hold(p)
                    | Kind::Click(p)
                    | Kind::Move(p) => self.platform.validate_point(p)?,
                    Kind::HandKey(hand) => {
                        self.platform.validate_point((hand.left, hand.top))?;
                        self.platform.validate_point((hand.right, hand.bottom))?;
                    }
                    _ => {}
                }
            }
        }
        self.engine
            .configure(&mut self.platform, profile.bindings, profile.suppress)?;
        for key in 1..256 {
            if self.platform.is_down(key) {
                self.engine.mark_down(key);
            }
        }
        self.pause_on_focus_loss = profile.pause_on_focus_loss;
        if self.shared.ticket() != ticket {
            return Ok(());
        }
        self.target = target;
        self.engine.start()?;
        self.report(
            Event {
                kind: RUNNING,
                window: target,
                ticket,
                ..Event::default()
            },
            false,
        );
        Ok(())
    }

    pub fn command(&mut self, command: Command) {
        let result = match command {
            Command::Start(profile, target, ticket) => self.start(profile, target, ticket),
            Command::Stop(reason, confirm, ticket) => self.stop_at(reason, confirm, ticket),
            Command::Shortcuts(stop, record) => {
                self.stop_chord = stop;
                self.record_chord = record;
                Ok(())
            }
            Command::Capture(capture, ticket) => self.begin_capture(capture, ticket),
        };
        if let Err(error) = result {
            self.fail(error);
        }
    }

    fn check_focus(&mut self) -> Result<()> {
        if self.engine.enabled {
            let fg = self.platform.foreground();
            if fg == 0
                || self.platform.own_window(fg)
                || (self.pause_on_focus_loss && fg != self.target)
            {
                self.shared.invalidate();
                self.stop(Reason::Focus as i32, false)?;
            }
        }
        Ok(())
    }

    pub fn foreground_changed(&mut self) {
        if let Err(error) = self.check_focus() {
            self.fail(error);
        }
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
        let maintenance = self.maintenance_deadline();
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
        if down && !blocked && self.hook_state().edge(key, true) {
            if key == 1 {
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
            return self.key(key, down);
        }
        if !down {
            if std::mem::take(&mut self.record_swallowed) {
                return true;
            }
            self.engine.physical_left(false);
            return false;
        }
        self.expire_capture();
        let Some(Capture::Point { request }) = self.capture else {
            self.engine.physical_left(true);
            return false;
        };
        self.record_swallowed = true;
        let current = self.platform.foreground();
        // A hook sees the click before Windows changes the foreground window.
        // Only the toolbar requests a click. Allow a direct click on an
        // external window while KeyHold still owns the foreground.
        let hit = self.platform.window_at(point);
        if hit == 0
            || self.platform.own_window(hit)
            || current == 0
            || (hit != current && !self.platform.own_window(current))
        {
            if let Err(err) =
                self.stop_at(Reason::CaptureCancelled as i32, false, self.capture_ticket)
            {
                self.fail(err);
            }
            return true;
        }
        if let Err(err) = self.stop_at(Reason::Point as i32, false, self.capture_ticket) {
            self.fail(err);
        } else {
            self.shared.push(Event {
                kind: RECORDED,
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
        self.stop(Reason::Point as i32, false)?;
        let (x, y) = self.platform.cursor()?;
        self.shared.push(Event {
            kind: POINT,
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
    }
}
