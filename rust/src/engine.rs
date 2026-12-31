use crate::trace;
use std::collections::HashMap;
use std::rc::Rc;
use std::time::Duration;

pub(crate) type Key = usize;
// Binding IDs keep the physical VK in the low byte. Bits 8..11 are
// Ctrl/Shift/Alt/Win and bit 12 requires an exact match.
pub(crate) fn matches_chord(id: Key, vk: Key, modifiers: usize) -> bool {
    let required = (id >> 8) & 15;
    id & 255 == vk
        && if id & 4096 != 0 {
            modifiers == required
        } else {
            modifiers & required == required
        }
}

pub(crate) fn modifiers(d: &[bool; 256]) -> usize {
    usize::from(d[162] || d[163])
        | (usize::from(d[160] || d[161]) << 1)
        | (usize::from(d[164] || d[165]) << 2)
        | (usize::from(d[91] || d[92]) << 3)
}

pub(crate) type Point = (i32, i32);
pub(crate) type Result<T> = std::result::Result<T, Error>;

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(crate) enum Error {
    Empty,
    NeedsRelease,
    Mouse(u32),
    MouseHook(u32),
    Keyboard(u32),
    DisplayChanged,
    OutsideDisplay(Point),
    Foreground,
    OutsideGame,
    GeometryChanged,
    Cursor(u32),
}

pub(crate) trait Output {
    fn now(&self) -> Duration;
    fn input_pending(&self) -> bool;
    // Check before latching an output. Cleanup must still work after focus loss.
    fn check_target(&self, point: Option<Point>) -> Result<()>;
    fn is_down(&self, key: Key) -> bool;
    fn cursor(&self) -> Result<Point>;
    fn press_here(&mut self) -> Result<()>;
    fn pulse_key(&mut self, key: Key) -> Result<()>;
    fn pulse_click(&mut self) -> Result<()>;
    fn press_at(&mut self, point: Point) -> Result<()>;
    fn move_to(&mut self, point: Point) -> Result<()>;
    fn release_mouse(&mut self) -> Result<()>;
    fn press_key(&mut self, key: Key) -> Result<()>;
    fn release_key(&mut self, key: Key) -> Result<()>;
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Eq, PartialEq)]
pub struct Hand {
    pub left: i32,
    pub top: i32,
    pub right: i32,
    pub bottom: i32,
    pub count: i32,
    pub keys: [i32; 5],
}

impl Hand {
    pub fn valid(self) -> bool {
        matches!(self.count, 3 | 5)
            && self.bottom > self.top
            && i64::from(self.right) - i64::from(self.left) >= i64::from(self.count)
            && self.keys[..self.count as usize]
                .iter()
                .all(|k| (1..256).contains(k))
    }

    fn slot(self, (x, y): Point) -> Option<Key> {
        if !(self.left..=self.right).contains(&x) || !(self.top..=self.bottom).contains(&y) {
            return None;
        }
        let width = i64::from(self.right) - i64::from(self.left);
        let column = (i64::from(x) - i64::from(self.left)) * i64::from(self.count) / width;
        Some(self.keys[column.min(i64::from(self.count - 1)) as usize] as Key)
    }
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(crate) enum Kind {
    Tap(Key),
    Click(Point),
    Move(Point),
    Hold(Point),
    Here,
    Visit(Point),
    Position(Point),
    Return,
    Loop,
    HandKey(Hand),
    Pulse(Key),
    PulseClick,
    ReturnOnUp,
}

#[derive(Clone, Copy)]
pub(crate) struct Action {
    pub relative: bool,
    pub kind: Kind,
    pub duration: u64,
    pub gap: u64,
}

struct Sequence {
    index: usize,
    due: Duration,
    finishing_gap: Option<u64>,
}

#[derive(Clone, Copy, Eq, PartialEq)]
enum MouseHold {
    None,
    Persistent,
    Click,
}

type Bindings = HashMap<Key, Vec<Action>>;

#[cfg(windows)]
pub(crate) struct Interception {
    pub down: [bool; 256],
    pub blocked: [bool; 256],
    pub bindings: Option<Rc<Bindings>>,
}

pub(crate) struct Engine {
    pub enabled: bool,
    pub active_key: Option<Key>,
    bindings: Rc<Bindings>,
    suppress: bool,
    down: [bool; 256],
    swallowed: [bool; 256],
    mouse: MouseHold,
    held_key: Option<Key>,
    sequence: Option<Sequence>,
    trigger_released: bool,
    // Only restore a displaced cursor if the user has not moved it since.
    displaced: Option<(Point, Point)>,
    return_on_up: Option<u64>,
}

impl Engine {
    pub fn new() -> Self {
        Self {
            enabled: false,
            active_key: None,
            bindings: Rc::default(),
            suppress: false,
            down: [false; 256],
            swallowed: [false; 256],
            mouse: MouseHold::None,
            held_key: None,
            sequence: None,
            trigger_released: false,
            displaced: None,
            return_on_up: None,
        }
    }

    pub fn configure(
        &mut self,
        out: &mut impl Output,
        bindings: HashMap<Key, Vec<Action>>,
        suppress: bool,
    ) -> Result<()> {
        self.stop(out)?;
        self.bindings = Rc::new(bindings);
        self.suppress = suppress;
        Ok(())
    }

    pub fn start(&mut self) -> Result<()> {
        if self.bindings.is_empty() {
            return Err(Error::Empty);
        }
        if self.needs_release() {
            return Err(Error::NeedsRelease);
        }
        self.enabled = true;
        Ok(())
    }

    pub fn stop(&mut self, out: &mut impl Output) -> Result<()> {
        self.enabled = false;
        self.active_key = None;
        self.sequence = None;
        self.displaced = None;
        self.return_on_up = None;
        // Retain physical down and interception bookkeeping until key-up.
        let released = self.release_outputs(out, false);
        trace::finish(3);
        released
    }

    pub fn needs_release(&self) -> bool {
        self.mouse != MouseHold::None || self.held_key.is_some()
    }

    pub fn modifiers(&self) -> usize {
        modifiers(&self.down)
    }

    // A nested hook needs read-only access to bindings even while output owns
    // &mut Engine. Share the immutable plan, never the running sequence.
    #[cfg(windows)]
    pub fn interception(&self) -> Interception {
        Interception {
            down: self.down,
            blocked: self.swallowed,
            bindings: (self.enabled && self.suppress).then(|| Rc::clone(&self.bindings)),
        }
    }

    // Called while stopped. A fresh physical mouse press supersedes a missing up.
    pub fn reset_mouse_button(&mut self, key: Key) {
        debug_assert!(matches!(key, 1 | 2 | 4..=6));
        self.down[key] = false;
        self.swallowed[key] = false;
    }

    pub fn mark_down(&mut self, key: Key) {
        self.down[key] = true;
    }

    // The mouse hook excludes injected input. Once a real press reaches the OS,
    // its matching physical up owns the button, even during a timed click.
    pub fn physical_left(&mut self, down: bool) {
        self.down[1] = down;
        if down {
            if self.mouse != MouseHold::None || self.displaced.is_some() {
                trace::event(7, [4, 0, 0, 0]);
            }
            self.mouse = MouseHold::None;
            self.displaced = None;
        }
    }

    pub fn swallowed(&self, key: Key) -> bool {
        self.swallowed[key]
    }

    pub fn deadline(&self) -> Option<Duration> {
        self.sequence.as_ref().map(|s| s.due)
    }

    fn release_mouse(&mut self, out: &mut impl Output) -> Result<()> {
        out.release_mouse()?;
        self.mouse = MouseHold::None;
        Ok(())
    }

    fn release_outputs(&mut self, out: &mut impl Output, keep_hold: bool) -> Result<()> {
        let keyboard = if let Some(key) = self.held_key {
            out.release_key(key).map(|()| self.held_key = None)
        } else {
            Ok(())
        };
        let mouse =
            if self.mouse != MouseHold::None && (!keep_hold || self.mouse == MouseHold::Click) {
                self.release_mouse(out)
            } else {
                Ok(())
            };
        // Both are attempted even if the first release fails.
        keyboard.and(mouse)
    }

    fn restore(&mut self, out: &mut impl Output) -> Result<()> {
        if let Some((origin, target)) = self.displaced.take() {
            if out.cursor()? == target {
                out.check_target(Some(origin))?;
                out.move_to(origin)?;
            } else {
                trace::event(7, [5, 0, 0, 0]);
            }
        }
        Ok(())
    }

    fn needs_key_down(&self, out: &impl Output, vk: Key) -> bool {
        // An intercepted down belongs to this hook until its matching up.
        // Keep tracking it for repeats, but it did not press the key in Windows.
        // For a passthrough key already held, leave the matching up to its owner.
        self.swallowed[vk] || !(self.down[vk] || out.is_down(vk))
    }

    fn pulse(&mut self, out: &mut impl Output, vk: Key) -> Result<()> {
        if !self.needs_key_down(out, vk) {
            trace::event(7, [1, vk as i32, 0, 0]);
            return Ok(());
        }
        out.check_target(None)?;
        self.held_key = Some(vk);
        out.pulse_key(vk)?;
        self.held_key = None;
        Ok(())
    }

    fn looping(&self, key: Key) -> bool {
        matches!(self.bindings[&key].last().map(|a| a.kind), Some(Kind::Loop))
    }

    // Only passthrough presses are observable via GetAsyncKeyState. A swallowed
    // trigger can read as up for the entire hold, especially in same-key macros.
    pub fn passthrough_loop_key(&self) -> Option<Key> {
        self.active_key
            .filter(|&id| !self.suppress && self.looping(id))
            .map(|id| id & 255)
    }

    pub fn advance(&mut self, out: &mut impl Output) -> Result<()> {
        let result = self.advance_core(out);
        if result.is_err() {
            let _ = self.stop(out);
        }
        result
    }

    fn advance_core(&mut self, out: &mut impl Output) -> Result<()> {
        while let (true, Some(key), Some(s)) =
            (self.enabled, self.active_key, self.sequence.as_ref())
        {
            // A pulse can run a nested hook. Yield before the next action even
            // when selection and click have no configured gap.
            if out.input_pending() || out.now() < s.due {
                break;
            }
            let index = s.index;
            if let Some(gap) = s.finishing_gap {
                self.release_outputs(out, true)?;
                trace::event(6, [2, gap as i32, 0, 0]);
                self.sequence = Some(Sequence {
                    index: index + 1,
                    due: out.now() + Duration::from_millis(gap),
                    finishing_gap: None,
                });
                if gap != 0 {
                    break;
                }
                continue;
            }
            let Some(action) = self.bindings[&key].get(index).copied() else {
                self.sequence = None;
                if self.trigger_released {
                    self.active_key = None;
                    self.release_outputs(out, false)?;
                    trace::finish(1);
                }
                break;
            };
            trace::action(index, action, s.due, || out.now());
            let finite = match action.kind {
                // Keep each action's timing, including a loop's only positive wait.
                // Never drag, reposition or release a user's physical left button.
                Kind::Click(_)
                | Kind::Visit(_)
                | Kind::Here
                | Kind::Hold(_)
                | Kind::Move(_)
                | Kind::Position(_)
                | Kind::PulseClick
                    if self.down[1] =>
                {
                    trace::event(7, [2, 0, 0, 0]);
                    matches!(action.kind, Kind::Click(_) | Kind::Visit(_) | Kind::Here)
                        || (matches!(action.kind, Kind::Hold(_)) && self.trigger_released)
                }
                Kind::Loop => {
                    // Only plans with a positive wait per cycle pass ABI validation.
                    self.sequence.as_mut().unwrap().index = 0;
                    continue;
                }
                Kind::HandKey(hand) => {
                    let cursor = out.cursor()?;
                    let Some(vk) = hand.slot(cursor) else {
                        trace::event(7, [3, 0, 0, 0]);
                        self.sequence.as_mut().unwrap().due = out.now() + Duration::from_millis(16);
                        break;
                    };
                    out.check_target(Some(cursor))?;
                    self.pulse(out, vk)?;
                    false
                }
                Kind::Pulse(vk) => {
                    self.pulse(out, vk)?;
                    false
                }
                Kind::Position(point) => {
                    out.check_target(Some(point))?;
                    self.displaced = Some((out.cursor()?, point));
                    out.move_to(point)?;
                    false
                }
                Kind::Here | Kind::PulseClick | Kind::Visit(_) => {
                    if self.mouse != MouseHold::None {
                        self.release_mouse(out)?;
                    }
                    let cursor = out.cursor()?;
                    if let Kind::Visit(point) = action.kind {
                        out.check_target(Some(point))?;
                        self.displaced = Some((cursor, point));
                    } else {
                        out.check_target(Some(cursor))?;
                    }
                    self.mouse = MouseHold::Click;
                    match action.kind {
                        Kind::Visit(point) => out.press_at(point)?,
                        Kind::Here => out.press_here()?,
                        _ => {
                            out.pulse_click()?;
                            self.mouse = MouseHold::None;
                        }
                    }
                    self.mouse == MouseHold::Click
                }
                Kind::ReturnOnUp if !self.trigger_released => {
                    trace::event(6, [3, action.gap as i32, 0, 0]);
                    self.return_on_up = Some(action.gap);
                    self.sequence = None;
                    break;
                }
                Kind::ReturnOnUp => {
                    trace::event(6, [2, action.gap as i32, 0, 0]);
                    self.sequence = Some(Sequence {
                        index: index + 1,
                        due: out.now() + Duration::from_millis(action.gap),
                        finishing_gap: None,
                    });
                    continue;
                }
                Kind::Return => {
                    self.restore(out)?;
                    false
                }
                Kind::Tap(vk) => {
                    if self.needs_key_down(out, vk) {
                        out.check_target(None)?;
                        // Track the output before calling the OS: it can partially succeed.
                        self.held_key = Some(vk);
                        out.press_key(vk)?;
                    } else {
                        trace::event(7, [1, vk as i32, 0, 0]);
                    }
                    // Keep the configured hold and gap even when the key was already down.
                    true
                }
                Kind::Click(point) | Kind::Hold(point)
                    if self.trigger_released || matches!(action.kind, Kind::Click(_)) =>
                {
                    if self.mouse != MouseHold::None {
                        self.release_mouse(out)?;
                    }
                    out.check_target(Some(point))?;
                    self.mouse = MouseHold::Click;
                    out.press_at(point)?;
                    true
                }
                Kind::Hold(point) => {
                    out.check_target(Some(point))?;
                    if self.mouse == MouseHold::None {
                        self.mouse = MouseHold::Persistent;
                        out.press_at(point)?;
                    } else {
                        out.move_to(point)?;
                    }
                    false
                }
                Kind::Move(point) => {
                    out.check_target(Some(point))?;
                    out.move_to(point)?;
                    false
                }
                Kind::Click(_) => unreachable!("click is always finite"),
            };
            self.sequence = Some(if finite {
                Sequence {
                    index,
                    due: out.now() + Duration::from_millis(action.duration),
                    finishing_gap: Some(action.gap),
                }
            } else {
                Sequence {
                    index: index + 1,
                    due: out.now() + Duration::from_millis(action.gap),
                    finishing_gap: None,
                }
            });
            if finite || action.gap != 0 {
                trace::event(
                    6,
                    if finite {
                        [1, action.duration as i32, 0, 0]
                    } else {
                        [2, action.gap as i32, 0, 0]
                    },
                );
                break;
            }
        }
        Ok(())
    }

    pub fn key_event(&mut self, out: &mut impl Output, key: Key, down: bool) -> Result<bool> {
        let result = self.key_core(out, key, down);
        if result.is_err() {
            let _ = self.stop(out);
        }
        result
    }

    fn key_core(&mut self, out: &mut impl Output, key: Key, down: bool) -> Result<bool> {
        if !down {
            trace::released(key);
            self.down[key] = false;
            let block = std::mem::take(&mut self.swallowed[key]);
            if let Some(key) = self.active_key.filter(|id| id & 255 == key) {
                self.trigger_released = true;
                if self.looping(key) {
                    self.sequence = None;
                    self.active_key = None;
                    self.release_outputs(out, false)?;
                    self.restore(out)?;
                    trace::finish(4);
                    return Ok(block);
                }
                if let Some(gap) = self.return_on_up.take() {
                    trace::event(6, [2, gap as i32, 0, 0]);
                    self.sequence = Some(Sequence {
                        index: self.bindings[&key].len() - 1,
                        due: out.now() + Duration::from_millis(gap),
                        finishing_gap: None,
                    });
                }
                if self.mouse == MouseHold::Persistent {
                    self.release_mouse(out)?;
                }
                if self.sequence.is_none() {
                    self.active_key = None;
                    trace::finish(1);
                }
            }
            return Ok(block);
        }
        if std::mem::replace(&mut self.down[key], true) {
            return Ok(self.swallowed[key]);
        }
        if !self.enabled {
            return Ok(false);
        }
        let mods = self.modifiers();
        let binding = self
            .bindings
            .keys()
            .find(|&&id| matches_chord(id, key, mods))
            .copied();
        if self.held_key == Some(key) && (binding.is_none() || !self.suppress) {
            // A physical down reaching Windows during a timed tap takes over its up.
            trace::event(7, [6, key as i32, 0, 0]);
            self.held_key = None;
        }
        let Some(binding) = binding else {
            return Ok(false);
        };
        if self.suppress {
            self.swallowed[key] = true;
        }
        let key = binding;
        if self.active_key.is_some() {
            trace::event(4, [binding as i32, self.sequence.is_some() as i32, 0, 0]);
        }
        self.sequence = None;
        self.return_on_up = None;
        // Battle clicks are independent. In particular, never keep dragging while
        // a hand-target binding waits for the pointer to enter a slot.
        let independent = self.bindings[&key].iter().any(|step| {
            matches!(
                step.kind,
                Kind::Here | Kind::Visit(_) | Kind::Position(_) | Kind::PulseClick
            )
        });
        self.release_outputs(out, !independent)?;
        self.restore(out)?;
        trace::finish(2);
        trace::begin(binding, self.suppress);
        self.active_key = Some(key);
        self.trigger_released = false;
        self.sequence = Some(Sequence {
            index: 0,
            due: out.now(),
            finishing_gap: None,
        });
        self.advance_core(out)?;
        Ok(self.suppress)
    }
}
