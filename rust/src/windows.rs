use crate::engine::{Error, Key, Output, Point, Result};
use crate::worker::{Command, Geometry, HookState, Platform, Shared, Worker};
use std::cell::{Cell, RefCell};
use std::collections::VecDeque;
use std::ffi::c_void;
use std::mem::size_of;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::ptr;
use std::sync::atomic::Ordering;
use std::sync::{mpsc, Arc};
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};

type Handle = isize;
type HookProc = unsafe extern "system" fn(i32, usize, isize) -> isize;
type WinEventProc = unsafe extern "system" fn(Handle, u32, Handle, i32, i32, u32, u32);

#[repr(C)]
#[derive(Clone, Copy, Default)]
struct WinPoint {
    x: i32,
    y: i32,
}

#[repr(C)]
#[derive(Default)]
struct Msg {
    hwnd: Handle,
    message: u32,
    wp: usize,
    lp: isize,
    time: u32,
    point: WinPoint,
    private: u32,
}

#[repr(C)]
struct KeyboardHook {
    vk: u32,
    scan: u32,
    flags: u32,
    time: u32,
    extra: usize,
}

#[repr(C)]
#[derive(Clone, Copy)]
struct MouseInput {
    x: i32,
    y: i32,
    data: u32,
    flags: u32,
    time: u32,
    extra: usize,
}

#[repr(C)]
#[derive(Clone, Copy)]
struct KeyInput {
    vk: u16,
    scan: u16,
    flags: u32,
    time: u32,
    extra: usize,
}

#[repr(C)]
union InputData {
    mouse: MouseInput,
    keyboard: KeyInput,
}

#[repr(C)]
struct Input {
    kind: u32,
    data: InputData,
}

#[link(name = "user32")]
extern "system" {
    fn SetWindowsHookExW(kind: i32, proc: Option<HookProc>, module: Handle, thread: u32) -> Handle;
    fn UnhookWindowsHookEx(hook: Handle) -> i32;
    fn CallNextHookEx(hook: Handle, code: i32, wp: usize, lp: isize) -> isize;
    fn SetWinEventHook(
        event_min: u32,
        event_max: u32,
        module: Handle,
        callback: WinEventProc,
        process: u32,
        thread: u32,
        flags: u32,
    ) -> Handle;
    fn UnhookWinEvent(hook: Handle) -> i32;
    fn PeekMessageW(msg: *mut Msg, hwnd: Handle, first: u32, last: u32, remove: u32) -> i32;
    fn TranslateMessage(msg: *const Msg) -> i32;
    fn DispatchMessageW(msg: *const Msg) -> isize;
    fn PostMessageW(hwnd: Handle, message: u32, wp: usize, lp: isize) -> i32;
    fn MsgWaitForMultipleObjectsEx(
        count: u32,
        handles: *const Handle,
        ms: u32,
        wake_mask: u32,
        flags: u32,
    ) -> u32;
    fn GetForegroundWindow() -> Handle;
    fn GetClientRect(hwnd: Handle, rect: *mut [i32; 4]) -> i32;
    fn ClientToScreen(hwnd: Handle, point: *mut WinPoint) -> i32;
    fn GetWindowRect(hwnd: Handle, rect: *mut [i32; 4]) -> i32;
    fn MonitorFromWindow(hwnd: Handle, flags: u32) -> Handle;
    fn GetMonitorInfoW(monitor: Handle, info: *mut MonitorInfo) -> i32;
    fn WindowFromPoint(point: WinPoint) -> Handle;
    fn GetAncestor(hwnd: Handle, flags: u32) -> Handle;
    fn GetWindowThreadProcessId(hwnd: Handle, pid: *mut u32) -> u32;
    fn GetCursorPos(point: *mut WinPoint) -> i32;
    fn GetAsyncKeyState(key: i32) -> i16;
    fn GetSystemMetrics(index: i32) -> i32;
    fn MonitorFromPoint(point: WinPoint, flags: u32) -> Handle;
    fn SendInput(count: u32, inputs: *const Input, size: i32) -> u32;
}

#[link(name = "kernel32")]
extern "system" {
    fn GetModuleHandleExW(flags: u32, address: *const u16, module: *mut Handle) -> i32;
    fn GetCurrentProcessId() -> u32;
    fn OpenProcess(access: u32, inherit: i32, pid: u32) -> Handle;
    fn QueryFullProcessImageNameW(
        process: Handle,
        flags: u32,
        path: *mut u16,
        length: *mut u32,
    ) -> i32;
    fn GetExitCodeProcess(process: Handle, code: *mut u32) -> i32;
    fn GetLastError() -> u32;
    fn CreateEventW(
        attributes: *const c_void,
        manual_reset: i32,
        initial: i32,
        name: *const u16,
    ) -> Handle;
    fn SetEvent(event: Handle) -> i32;
    fn CreateWaitableTimerExW(
        attributes: *const c_void,
        name: *const u16,
        flags: u32,
        access: u32,
    ) -> Handle;
    fn SetWaitableTimer(
        timer: Handle,
        due: *const i64,
        period: i32,
        completion: *const c_void,
        argument: *const c_void,
        resume: i32,
    ) -> i32;
    fn CancelWaitableTimer(timer: Handle) -> i32;
    fn WaitForSingleObject(handle: Handle, ms: u32) -> u32;
    fn CloseHandle(handle: Handle) -> i32;
}

const EXTRA: usize = 0x4b48_4d31;
const INFINITE: u32 = u32::MAX;
const EVENTS_READY: u32 = 0x8001; // WM_APP + 1, on the WinForms receiver only.
const NOTIFY_RETRY_MS: u32 = 25;

fn notify_ui(shared: &Shared) -> bool {
    shared.notify(|window| unsafe { PostMessageW(window, EVENTS_READY, 0, 0) != 0 })
}

fn mouse_input(x: i32, y: i32, flags: u32) -> Input {
    Input {
        kind: 0,
        data: InputData {
            mouse: MouseInput {
                x,
                y,
                data: 0,
                flags,
                time: 0,
                extra: EXTRA,
            },
        },
    }
}

fn mouse_move((x, y): Point) -> Result<Input> {
    let (left, top, width, height) = unsafe {
        (
            GetSystemMetrics(76),
            GetSystemMetrics(77),
            GetSystemMetrics(78),
            GetSystemMetrics(79),
        )
    };
    let dx = i64::from(x) - i64::from(left);
    let dy = i64::from(y) - i64::from(top);
    if dx < 0 || dy < 0 || dx >= i64::from(width) || dy >= i64::from(height) {
        return Err(Error::DisplayChanged);
    }
    let center =
        |offset: i64, size: i32| ((offset * 65536 + 32768) / i64::from(size)).min(65535) as i32;
    Ok(mouse_input(
        center(dx, width),
        center(dy, height),
        0x8000 | 0x4000 | 0x2000 | 1,
    ))
}

// Capture the native result before any diagnostics call can change LastError.
fn send(inputs: &[Input], failure: fn(u32) -> Error, operation: i32, vk: Key) -> Result<()> {
    let requested = inputs.len() as u32;
    let sent = unsafe { SendInput(requested, inputs.as_ptr(), size_of::<Input>() as i32) };
    let error = if sent == requested {
        0
    } else {
        unsafe { GetLastError() }
    };
    send_result(operation, vk, requested, sent, error, failure)
}

#[inline]
fn send_result(
    operation: i32,
    vk: Key,
    requested: u32,
    sent: u32,
    error: u32,
    failure: fn(u32) -> Error,
) -> Result<()> {
    crate::trace::event(
        operation,
        [vk as i32, sent as i32, requested as i32, error as i32],
    );
    if sent == requested {
        Ok(())
    } else {
        Err(failure(error))
    }
}

fn key_input(key: Key, up: bool) -> Input {
    let extended = matches!(key, 33..=40 | 45 | 46 | 111);
    let flags = (u32::from(up) << 1) | u32::from(extended);
    Input {
        kind: 1,
        data: InputData {
            keyboard: KeyInput {
                vk: key as u16,
                scan: 0,
                flags,
                time: 0,
                extra: EXTRA,
            },
        },
    }
}

fn send_key(key: Key, up: bool) -> Result<()> {
    send(
        &[key_input(key, up)],
        Error::Keyboard,
        if up { 21 } else { 20 },
        key,
    )
}

struct Process(Handle);

impl Drop for Process {
    fn drop(&mut self) {
        unsafe {
            CloseHandle(self.0);
        }
    }
}

fn window_pid(window: Handle) -> u32 {
    let mut pid = 0;
    unsafe {
        GetWindowThreadProcessId(window, &mut pid);
    }
    pid
}

fn game_image(path: &[u16]) -> bool {
    let name = path
        .rsplit(|&c| c == 92 || c == 47)
        .next()
        .unwrap_or_default();
    String::from_utf16_lossy(name).eq_ignore_ascii_case("BlueArchive.exe")
}

impl Process {
    fn open(pid: u32) -> Result<Self> {
        const PROCESS_QUERY_LIMITED_INFORMATION: u32 = 0x1000;
        let handle = unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid) };
        if handle == 0 {
            return Err(Error::Foreground);
        }
        Ok(Self(handle))
    }

    fn is_game(&self) -> bool {
        let mut path = vec![0u16; 32768];
        let mut len = path.len() as u32;
        let ok = unsafe { QueryFullProcessImageNameW(self.0, 0, path.as_mut_ptr(), &mut len) };
        ok != 0 && game_image(&path[..len as usize])
    }

    fn alive(&self) -> bool {
        const STILL_ACTIVE: u32 = 259;
        let mut code = 0;
        unsafe { GetExitCodeProcess(self.0, &mut code) != 0 && code == STILL_ACTIVE }
    }
}

#[repr(C)]
#[derive(Default)]
struct MonitorInfo {
    size: u32,
    monitor: [i32; 4],
    work: [i32; 4],
    flags: u32,
}

pub(crate) fn game_window(hwnd: Handle) -> bool {
    hwnd != 0 && Process::open(window_pid(hwnd)).is_ok_and(|process| process.is_game())
}

fn client_area(hwnd: Handle) -> Option<[i32; 4]> {
    let mut rect = [0; 4];
    let mut origin = WinPoint::default();
    if unsafe { GetClientRect(hwnd, &mut rect) == 0 || ClientToScreen(hwnd, &mut origin) == 0 }
        || rect[2] < 2
        || rect[3] < 2
    {
        return None;
    }
    Some([origin.x, origin.y, rect[2], rect[3]])
}

fn geometry(hwnd: Handle) -> Option<Geometry> {
    const MONITOR_DEFAULTTONEAREST: u32 = 2;
    let mut window = [0; 4];
    let mut info = MonitorInfo {
        size: size_of::<MonitorInfo>() as u32,
        ..Default::default()
    };
    unsafe {
        if GetWindowRect(hwnd, &mut window) == 0 || window[2] <= window[0] || window[3] <= window[1]
        {
            return None;
        }
        let monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if monitor == 0 || GetMonitorInfoW(monitor, &mut info) == 0 {
            return None;
        }
    }
    Some(Geometry {
        client: client_area(hwnd)?,
        window,
        monitor: info.monitor,
    })
}

struct GameWindow {
    bounds: Geometry,
    hwnd: Handle,
    pid: u32,
    process: Process,
}

struct Windows {
    module: Handle,
    mouse_hook: Handle,
    wake: Handle,
    clock: Instant,
    game: Option<GameWindow>,
}

impl Output for Windows {
    fn now(&self) -> Duration {
        self.clock.elapsed()
    }
    fn check_target(&self, point: Option<Point>) -> Result<()> {
        let game = self.game.as_ref().ok_or(Error::Foreground)?;
        if LOST_FOCUS.with(Cell::get)
            || self.foreground() != game.hwnd
            || window_pid(game.hwnd) != game.pid
            || !game.process.alive()
        {
            return Err(Error::Foreground);
        }
        // WinEvents may trail input, or registration may have failed. Check
        // again before committing any action, including a zero-gap click.
        if GEOMETRY_CHANGED.with(Cell::get) || geometry(game.hwnd) != Some(game.bounds) {
            return Err(Error::GeometryChanged);
        }
        if point.is_some_and(|p| {
            !crate::worker::inside_client(game.bounds.client, p) || self.window_at(p) != game.hwnd
        }) {
            return Err(Error::OutsideGame);
        }
        Ok(())
    }
    fn input_pending(&self) -> bool {
        input_pending()
    }
    fn is_down(&self, key: Key) -> bool {
        unsafe { GetAsyncKeyState(key as i32) < 0 }
    }
    fn cursor(&self) -> Result<Point> {
        let mut point = WinPoint::default();
        if unsafe { GetCursorPos(&mut point) } != 0 {
            Ok((point.x, point.y))
        } else {
            Err(Error::Cursor(unsafe { GetLastError() }))
        }
    }
    fn press_here(&mut self) -> Result<()> {
        send(&[mouse_input(0, 0, 2)], Error::Mouse, 23, 0)
    }
    fn pulse_key(&mut self, key: Key) -> Result<()> {
        send(
            &[key_input(key, false), key_input(key, true)],
            Error::Keyboard,
            22,
            key,
        )
    }
    fn pulse_click(&mut self) -> Result<()> {
        send(
            &[mouse_input(0, 0, 2), mouse_input(0, 0, 4)],
            Error::Mouse,
            24,
            0,
        )
    }
    fn press_at(&mut self, point: Point) -> Result<()> {
        send(
            &[mouse_move(point)?, mouse_input(0, 0, 2)],
            Error::Mouse,
            25,
            0,
        )
    }
    fn move_to(&mut self, point: Point) -> Result<()> {
        send(&[mouse_move(point)?], Error::Mouse, 26, 0)
    }
    fn release_mouse(&mut self) -> Result<()> {
        send(&[mouse_input(0, 0, 4)], Error::Mouse, 27, 0)
    }
    fn press_key(&mut self, key: Key) -> Result<()> {
        send_key(key, false)
    }
    fn release_key(&mut self, key: Key) -> Result<()> {
        send_key(key, true)
    }
}

impl Drop for Windows {
    fn drop(&mut self) {
        let _ = self.set_mouse_hook(false);
    }
}

impl Platform for Windows {
    fn set_mouse_hook(&mut self, enabled: bool) -> Result<bool> {
        if enabled == (self.mouse_hook != 0) {
            return Ok(false);
        }
        if enabled {
            let hook = unsafe { SetWindowsHookExW(14, Some(mouse_proc), self.module, 0) };
            if hook == 0 {
                return Err(Error::MouseHook(unsafe { GetLastError() }));
            }
            self.mouse_hook = hook;
        } else {
            if unsafe { UnhookWindowsHookEx(self.mouse_hook) } == 0 {
                let code = unsafe { GetLastError() };
                const ERROR_INVALID_HOOK_HANDLE: u32 = 1404;
                if code != ERROR_INVALID_HOOK_HANDLE {
                    return Err(Error::MouseHook(code));
                }
            }
            self.mouse_hook = 0;
        }
        Ok(true)
    }

    fn foreground(&self) -> isize {
        unsafe { GetForegroundWindow() }
    }
    fn geometry(&self, hwnd: Handle) -> Option<Geometry> {
        geometry(hwnd)
    }
    fn locked_geometry(&self) -> Option<Geometry> {
        self.game.as_ref().map(|g| g.bounds)
    }
    fn pid(&self, window: Handle) -> u32 {
        window_pid(window)
    }
    fn is_game(&self, hwnd: Handle) -> bool {
        game_window(hwnd)
    }
    fn lock_game(&mut self, hwnd: Handle) -> Result<()> {
        let pid = window_pid(hwnd);
        let process = Process::open(pid)?;
        if !process.is_game() {
            return Err(Error::Foreground);
        }
        let bounds = geometry(hwnd).ok_or(Error::GeometryChanged)?;
        self.game = Some(GameWindow {
            hwnd,
            pid,
            process,
            bounds,
        });
        TARGET_BOUNDS.with(|slot| slot.set(Some(bounds)));
        GEOMETRY_CHANGED.with(|changed| changed.set(false));
        TARGET_WINDOW.with(|target| target.set(hwnd));
        LOST_FOCUS.with(|lost| lost.set(false));
        self.check_target(None)
    }
    fn unlock_game(&mut self) {
        self.game = None;
        TARGET_WINDOW.with(|target| target.set(0));
        TARGET_BOUNDS.with(|slot| slot.set(None));
    }
    fn own_window(&self, window: isize) -> bool {
        window_pid(window) == unsafe { GetCurrentProcessId() }
    }
    fn window_at(&self, (x, y): Point) -> isize {
        const GA_ROOT: u32 = 2;
        unsafe { GetAncestor(WindowFromPoint(WinPoint { x, y }), GA_ROOT) }
    }
    fn validate_point(&self, (x, y): Point) -> Result<()> {
        if unsafe { MonitorFromPoint(WinPoint { x, y }, 0) } != 0 {
            Ok(())
        } else {
            Err(Error::OutsideDisplay((x, y)))
        }
    }
}

struct PendingInput {
    key: Key,
    down: bool,
    point: Point,
    blocked: bool,
}

thread_local! {
    static STATE: RefCell<Option<Worker<Windows>>> = const { RefCell::new(None) };
    // Separate from STATE: Win32 can re-enter a hook while the worker is sending input.
    static ROUTING: RefCell<Option<HookState>> = const { RefCell::new(None) };
    static PENDING: RefCell<VecDeque<PendingInput>> = const { RefCell::new(VecDeque::new()) };
    static TARGET_WINDOW: Cell<Handle> = const { Cell::new(0) };
    static TARGET_BOUNDS: Cell<Option<Geometry>> = const { Cell::new(None) };
    static GEOMETRY_CHANGED: Cell<bool> = const { Cell::new(false) };
    static LOST_FOCUS: Cell<bool> = const { Cell::new(false) };
    static FOREGROUND_CHANGED: Cell<bool> = const { Cell::new(false) };
    static FOREGROUND_WAKE: Cell<Handle> = const { Cell::new(0) };
}

const EVENT_SYSTEM_FOREGROUND: u32 = 3;
const EVENT_OBJECT_LOCATIONCHANGE: u32 = 0x800b;

unsafe extern "system" fn foreground_proc(
    _: Handle,
    event: u32,
    hwnd: Handle,
    object: i32,
    child: i32,
    _: u32,
    _: u32,
) {
    // No worker borrow here. Coalescing wakeups must not lose a transient
    // switch or resize that is undone before the pump processes the event.
    let target = TARGET_WINDOW.with(Cell::get);
    if event == EVENT_OBJECT_LOCATIONCHANGE {
        if target == 0
            || hwnd != target
            || object != 0
            || child != 0
            || geometry(hwnd) == TARGET_BOUNDS.with(Cell::get)
        {
            return;
        }
        GEOMETRY_CHANGED.with(|changed| changed.set(true));
    } else if target != 0 && hwnd != target {
        LOST_FOCUS.with(|lost| lost.set(true));
    }
    FOREGROUND_CHANGED.with(|changed| {
        if !changed.replace(true) {
            FOREGROUND_WAKE.with(|wake| {
                if wake.get() != 0 {
                    SetEvent(wake.get());
                }
            });
        }
    });
}

#[repr(C)]
struct MouseHook {
    point: WinPoint,
    data: u32,
    flags: u32,
    time: u32,
    extra: usize,
}

fn mouse_key(message: usize, data: u32) -> Option<(Key, bool)> {
    let key = match message {
        0x201 | 0x202 => 1,
        0x204 | 0x205 => 2,
        0x207 | 0x208 => 4,
        0x20b | 0x20c => match data >> 16 {
            1 => 5,
            2 => 6,
            _ => return None,
        },
        _ => return None,
    };
    Some((key, matches!(message, 0x201 | 0x204 | 0x207 | 0x20b)))
}

unsafe extern "system" fn mouse_proc(code: i32, wp: usize, lp: isize) -> isize {
    if code == 0 && lp != 0 && wp != 0x200 {
        let event = &*(lp as *const MouseHook);
        if event.flags & 3 == 0 {
            if let Some((key, down)) = mouse_key(wp, event.data) {
                if dispatch_input(key, down, (event.point.x, event.point.y)) {
                    return 1;
                }
            }
        }
    }
    CallNextHookEx(0, code, wp, lp)
}

unsafe extern "system" fn hook_proc(code: i32, wp: usize, lp: isize) -> isize {
    if code == 0 && lp != 0 && matches!(wp, 0x100 | 0x101 | 0x104 | 0x105) {
        let event = &*(lp as *const KeyboardHook);
        if event.flags & 0x10 == 0 {
            // Ignore injected events before borrowing thread-local state.
            let key = event.vk as usize;
            let down = matches!(wp, 0x100 | 0x104);
            if dispatch_input(key, down, (0, 0)) {
                return 1;
            }
        }
    }
    CallNextHookEx(0, code, wp, lp)
}

fn prepare_hooks(worker: &Worker<impl Platform>) {
    ROUTING.with_borrow_mut(|state| *state = Some(worker.hook_state()));
}

pub(crate) fn route_input<P: Platform>(
    state: &RefCell<Option<Worker<P>>>,
    key: Key,
    down: bool,
    point: Point,
) -> bool {
    if key >= 256 {
        return false;
    }
    let Ok(mut state) = state.try_borrow_mut() else {
        let blocked = ROUTING.with_borrow_mut(|route| route.as_mut().map(|r| r.edge(key, down)));
        if let Some(blocked) = blocked {
            PENDING.with_borrow_mut(|queue| {
                queue.push_back(PendingInput {
                    key,
                    down,
                    point,
                    blocked,
                })
            });
            return blocked;
        }
        return false;
    };
    let Some(worker) = state.as_mut() else {
        return false;
    };
    if worker.shared.quit.load(Ordering::Acquire) {
        return false;
    }
    let mut route = worker.hook_state();
    route.edge(key, down);
    ROUTING.with_borrow_mut(|slot| *slot = Some(route));
    let blocked = worker.mouse_button(key, down, point);
    drain_pending(worker);
    blocked
}

pub(crate) fn input_pending() -> bool {
    !PENDING.with_borrow(VecDeque::is_empty)
}

fn drain_pending(worker: &mut Worker<impl Platform>) {
    // Pop before dispatch: releasing an owned input can itself run another hook.
    while let Some(input) = PENDING.with_borrow_mut(VecDeque::pop_front) {
        worker.deferred_input(input.key, input.down, input.point, input.blocked);
    }
}

pub(crate) fn service_inputs(worker: &mut Worker<impl Platform>) -> Option<Duration> {
    loop {
        drain_pending(worker);
        prepare_hooks(worker);
        let deadline = worker.service();
        // Recompute the wait after a nested release, even for an indefinite hold.
        if !input_pending() {
            return deadline;
        }
    }
}

fn dispatch_input(key: Key, down: bool, point: Point) -> bool {
    let result = catch_unwind(AssertUnwindSafe(|| {
        STATE.with(|state| {
            let blocked = route_input(state, key, down, point);
            // An up that completes the last intercepted pair may arrive inside
            // the wait, with no queued message or timer to wake the pump.
            if let Ok(slot) = state.try_borrow() {
                if let Some(w) = slot.as_ref() {
                    if w.platform.mouse_hook != 0 && !w.needs_mouse_hook() {
                        unsafe {
                            SetEvent(w.platform.wake);
                        }
                    }
                }
            }
            blocked
        })
    }));
    match result {
        Ok(true) => return true,
        Ok(false) => {}
        Err(_) => {
            // Release program-owned inputs and stop at the pump boundary.
            // Even failure reporting cannot unwind through a Win32 callback.
            let _ = catch_unwind(AssertUnwindSafe(|| {
                STATE.with(|state| {
                    if let Ok(mut state) = state.try_borrow_mut() {
                        if let Some(worker) = state.as_mut() {
                            worker.shared.quit.store(true, Ordering::Release);
                            worker.thread_failed(0);
                        }
                    }
                })
            }));
        }
    }
    false
}

struct Wake(Handle);
impl Wake {
    fn signal(&self) {
        unsafe {
            SetEvent(self.0);
        }
    }
}
impl Drop for Wake {
    fn drop(&mut self) {
        unsafe {
            CloseHandle(self.0);
        }
    }
}

// Install and retire the process-scoped location listener in the pump,
// never from a low-level keyboard/mouse callback.
#[derive(Default)]
struct LocationWatch {
    pid: u32,
    hook: Handle,
}

impl LocationWatch {
    fn follow(&mut self, pid: u32) {
        if pid == self.pid {
            return;
        }
        if self.hook != 0 {
            unsafe {
                UnhookWinEvent(self.hook);
            }
            self.hook = 0;
        }
        self.pid = pid;
        if pid != 0 {
            self.hook = unsafe {
                SetWinEventHook(
                    EVENT_OBJECT_LOCATIONCHANGE,
                    EVENT_OBJECT_LOCATIONCHANGE,
                    0,
                    foreground_proc,
                    pid,
                    0,
                    0,
                )
            };
        }
    }
}

impl Drop for LocationWatch {
    fn drop(&mut self) {
        self.follow(0);
    }
}

struct ForegroundWatch(Handle);

impl ForegroundWatch {
    fn new(wake: &Wake) -> Option<Self> {
        const WINEVENT_OUTOFCONTEXT: u32 = 0;
        FOREGROUND_WAKE.with(|slot| slot.set(wake.0));
        let hook = unsafe {
            SetWinEventHook(
                EVENT_SYSTEM_FOREGROUND,
                EVENT_SYSTEM_FOREGROUND,
                0,
                foreground_proc,
                0,
                0,
                WINEVENT_OUTOFCONTEXT,
            )
        };
        if hook == 0 {
            FOREGROUND_WAKE.with(|slot| slot.set(0));
            return None;
        }
        Some(Self(hook))
    }
}

impl Drop for ForegroundWatch {
    fn drop(&mut self) {
        unsafe { UnhookWinEvent(self.0) };
        FOREGROUND_WAKE.with(|slot| slot.set(0));
        FOREGROUND_CHANGED.with(|changed| changed.set(false));
    }
}

struct ActionTimer {
    handle: Handle,
    armed: bool,
}

impl ActionTimer {
    fn new() -> Option<Self> {
        const HIGH_RESOLUTION: u32 = 0x0000_0002;
        const SYNCHRONIZE_AND_MODIFY_STATE: u32 = 0x0010_0002;
        let handle = unsafe {
            CreateWaitableTimerExW(
                ptr::null(),
                ptr::null(),
                HIGH_RESOLUTION,
                SYNCHRONIZE_AND_MODIFY_STATE,
            )
        };
        (handle != 0).then(|| Self {
            handle,
            armed: false,
        })
    }

    fn arm(&mut self, delay: Duration) -> bool {
        // Action delays are bounded by profile validation. A negative value is
        // relative; round up to the next 100 ns.
        let due = -(delay.as_nanos().div_ceil(100) as i64);
        if unsafe { SetWaitableTimer(self.handle, &due, 0, ptr::null(), ptr::null(), 0) } == 0 {
            return false;
        }
        self.armed = true;
        true
    }

    fn cancel(&mut self) {
        if self.armed {
            unsafe { CancelWaitableTimer(self.handle) };
            self.armed = false;
        }
    }
}

impl Drop for ActionTimer {
    fn drop(&mut self) {
        unsafe { CloseHandle(self.handle) };
    }
}

fn message_timeout(delay: Option<Duration>) -> u32 {
    delay.map_or(INFINITE, |delay| {
        delay
            .as_nanos()
            .div_ceil(1_000_000)
            .min((INFINITE - 1) as u128) as u32
    })
}

pub struct Runtime {
    pub(crate) shared: Arc<Shared>,
    wake: Arc<Wake>,
    thread: Option<JoinHandle<()>>,
}

impl Runtime {
    pub(crate) fn spawn(supported: [bool; 256]) -> std::result::Result<Self, u32> {
        let event = unsafe { CreateEventW(ptr::null(), 0, 0, ptr::null()) };
        if event == 0 {
            return Err(unsafe { GetLastError() });
        }
        let wake = Arc::new(Wake(event));
        let shared = Arc::new(Shared::default());
        let (ready, wait) = mpsc::sync_channel(1);
        let worker_shared = Arc::clone(&shared);
        let worker_wake = Arc::clone(&wake);
        let thread = thread::Builder::new()
            .name("KeyHold keyboard (Rust)".into())
            .spawn(move || run(supported, worker_shared, worker_wake, ready))
            .map_err(|e| e.raw_os_error().unwrap_or(0) as u32)?;
        match wait.recv_timeout(Duration::from_secs(5)) {
            Ok(Ok(())) => Ok(Self {
                shared,
                wake,
                thread: Some(thread),
            }),
            Ok(Err(error)) => {
                let _ = thread.join();
                Err(error)
            }
            Err(_) => {
                shared.quit.store(true, Ordering::Release);
                wake.signal();
                Err(1460)
            }
        }
    }

    pub(crate) fn post(&self, command: Command) -> bool {
        if self.shared.dead.load(Ordering::Acquire) {
            return false;
        }
        self.shared.commands.lock().unwrap().push_back(command);
        self.wake.signal();
        true
    }

    pub(crate) fn set_notification_window(&self, window: Handle) {
        self.shared.set_notification_window(window);
        if notify_ui(&self.shared) {
            self.wake.signal();
        }
    }
}

impl Drop for Runtime {
    fn drop(&mut self) {
        self.shared.invalidate();
        self.shared.quit.store(true, Ordering::Release);
        self.wake.signal();
        if let Some(thread) = self.thread.take() {
            let _ = thread.join();
        }
    }
}

fn run(
    supported: [bool; 256],
    shared: Arc<Shared>,
    wake: Arc<Wake>,
    ready: mpsc::SyncSender<std::result::Result<(), u32>>,
) {
    let mut msg = Msg::default();
    // Force creation of the owning thread's message queue before installing the hook.
    unsafe {
        PeekMessageW(&mut msg, 0, 0, 0, 0);
    }
    let mut module = 0;
    let hook = unsafe {
        if GetModuleHandleExW(0x4 | 0x2, hook_proc as *const () as *const u16, &mut module) == 0 {
            0
        } else {
            SetWindowsHookExW(13, Some(hook_proc), module, 0)
        }
    };
    if hook == 0 {
        let _ = ready.send(Err(unsafe { GetLastError() }));
        return;
    }
    let foreground_watch = ForegroundWatch::new(&wake);
    STATE.with(|state| {
        *state.borrow_mut() = Some(Worker::new(
            Windows {
                module,
                mouse_hook: 0,
                wake: wake.0,
                clock: Instant::now(),
                game: None,
            },
            supported,
            Arc::clone(&shared),
            foreground_watch.is_some(),
        ))
    });
    if ready.send(Ok(())).is_ok() {
        let result = catch_unwind(AssertUnwindSafe(|| pump(&shared, &wake, &mut msg)));
        if !matches!(result, Ok(Ok(()))) {
            let code = match result {
                Ok(Err(code)) => code,
                _ => 0,
            };
            STATE.with(|state| state.borrow_mut().as_mut().unwrap().thread_failed(code));
        }
    }
    drop(foreground_watch);
    ROUTING.with_borrow_mut(|slot| *slot = None);
    STATE.with(|state| {
        if let Some(mut worker) = state.borrow_mut().take() {
            worker.shutdown();
        }
    });
    unsafe {
        UnhookWindowsHookEx(hook);
    }
    shared.dead.store(true, Ordering::Release);
    // A terminal error can be queued after the last iteration of the pump.
    while notify_ui(&shared) && !shared.quit.load(Ordering::Acquire) {
        if unsafe { WaitForSingleObject(wake.0, NOTIFY_RETRY_MS) } == u32::MAX {
            break;
        }
    }
}

fn pump(shared: &Shared, wake: &Wake, msg: &mut Msg) -> std::result::Result<(), u32> {
    let mut location_watch = LocationWatch::default();
    let mut action_timer = ActionTimer::new();
    let mut handles = [wake.0, 0];
    while !shared.quit.load(Ordering::Acquire) {
        // Win32 invokes WH_KEYBOARD_LL while pumping messages. Do not hold a
        // thread-local borrow across the message pump or wait.
        for _ in 0..64 {
            if shared.quit.load(Ordering::Acquire) || unsafe { PeekMessageW(msg, 0, 0, 0, 1) } == 0
            {
                break;
            }
            if msg.message == 0x12 {
                return Err(0);
            }
            unsafe {
                TranslateMessage(msg);
                DispatchMessageW(msg);
            }
        }
        if shared.quit.load(Ordering::Acquire) {
            break;
        }
        let commands = std::mem::take(&mut *shared.commands.lock().unwrap());
        let (deadline, action_deadline, clock, pid) = STATE.with(|state| {
            let mut state = state.borrow_mut();
            let worker = state.as_mut().unwrap();
            if FOREGROUND_CHANGED.with(|changed| changed.replace(false)) {
                prepare_hooks(worker);
                worker.foreground_changed();
                drain_pending(worker);
            }
            for command in commands {
                if shared.quit.load(Ordering::Acquire) {
                    break;
                }
                prepare_hooks(worker);
                worker.command(command);
                drain_pending(worker);
            }
            let deadline = service_inputs(worker);
            let watch = worker.observe_foreground();
            let deadline = if input_pending() {
                service_inputs(worker)
            } else {
                deadline
            };
            (
                deadline.into_iter().chain(watch).min(),
                worker.action_deadline(),
                worker.platform.clock,
                worker.platform.game.as_ref().map_or(0, |game| game.pid),
            )
        });
        if shared.quit.load(Ordering::Acquire) {
            break;
        }
        location_watch.follow(pid);
        let retry_notification = notify_ui(shared);
        let now = clock.elapsed();
        let mut delay = deadline.map(|at| at.saturating_sub(now));
        if retry_notification {
            let retry = Duration::from_millis(NOTIFY_RETRY_MS.into());
            delay = Some(delay.map_or(retry, |delay| delay.min(retry)));
        }
        let mut count = 1;
        if let Some(timer) = action_timer.as_mut() {
            // The timer can wake the thread at the action deadline even if the
            // ordinary maintenance timeout would return late.
            let action_delay = action_deadline.map(|at| at.saturating_sub(now));
            if action_delay.is_some_and(|delay| !delay.is_zero() && timer.arm(delay)) {
                handles[1] = timer.handle;
                count = 2;
            } else {
                timer.cancel();
            }
        }
        let wait = message_timeout(delay);
        // QS_ALLINPUT | MWMO_INPUTAVAILABLE; wait for the next macro deadline,
        // maintenance tick, posted command, or incoming Win32 message.
        if unsafe { MsgWaitForMultipleObjectsEx(count, handles.as_ptr(), wait, 0x04ff, 0x0004) }
            == u32::MAX
        {
            return Err(unsafe { GetLastError() });
        }
    }
    Ok(())
}

#[cfg(test)]
#[test]
fn native_x64_layout() {
    assert_eq!(
        (
            size_of::<Input>(),
            size_of::<Msg>(),
            size_of::<KeyboardHook>()
        ),
        (40, 48, 24)
    );
}

#[cfg(test)]
#[test]
fn fallback_timeout_rounds_up_without_turning_finite_waits_into_infinite_waits() {
    assert_eq!(message_timeout(None), INFINITE);
    assert_eq!(message_timeout(Some(Duration::ZERO)), 0);
    assert_eq!(message_timeout(Some(Duration::from_nanos(1))), 1);
    assert_eq!(message_timeout(Some(Duration::from_micros(10_001))), 11);
    assert_eq!(message_timeout(Some(Duration::MAX)), INFINITE - 1);
}

#[cfg(test)]
#[test]
fn action_timer_shares_the_message_wait_with_the_command_event() {
    let Some(mut timer) = ActionTimer::new() else {
        return; // This platform uses the tested fallback timeout.
    };
    let event = unsafe { CreateEventW(ptr::null(), 0, 0, ptr::null()) };
    assert_ne!(event, 0);
    let wake = Wake(event);
    let handles = [wake.0, timer.handle];
    assert!(timer.arm(Duration::from_secs(1)));
    wake.signal();
    let wait = || unsafe { MsgWaitForMultipleObjectsEx(2, handles.as_ptr(), 2000, 0x04ff, 4) };
    assert_eq!(wait(), 0);
    assert!(timer.arm(Duration::from_millis(10)));
    assert_eq!(wait(), 1);
}

#[cfg(test)]
#[test]
fn foreground_callback_coalesces_wake_signals_until_serviced() {
    let event = unsafe { CreateEventW(ptr::null(), 0, 0, ptr::null()) };
    assert_ne!(event, 0);
    let wake = Wake(event);
    FOREGROUND_WAKE.with(|slot| slot.set(wake.0));
    let notify = || unsafe { foreground_proc(0, 3, 0, 0, 0, 0, 0) };
    let poll = || unsafe { WaitForSingleObject(wake.0, 0) };
    notify();
    assert_eq!(poll(), 0);
    notify();
    assert_eq!(poll(), 0x102);
    assert!(FOREGROUND_CHANGED.with(|changed| changed.replace(false)));
    notify();
    assert_eq!(poll(), 0);
    FOREGROUND_WAKE.with(|slot| slot.set(0));
    FOREGROUND_CHANGED.with(|changed| changed.set(false));
}

#[test]
fn physical_mouse_buttons() {
    assert_eq!(size_of::<MouseHook>(), 32);
    assert_eq!(mouse_key(0x20b, 1 << 16), Some((5, true)));
    assert_eq!(mouse_key(0x20c, 2 << 16), Some((6, false)));
    assert_eq!(mouse_key(0x204, 0), Some((2, true)));
    assert_eq!(mouse_key(0x208, 0), Some((4, false)));
    assert_eq!(mouse_key(0x20a, 0), None);
}

#[test]
fn blue_archive_matches_only_the_process_basename() {
    for (path, ok) in [
        (r"C:\Games\BlueArchive.exe", true),
        (r"D:\游戏\BLUEARCHIVE.EXE", true),
        ("BlueArchive.exe.bak", false),
        ("OtherBlueArchive.exe", false),
        (r"C:\BlueArchive.exe\launcher.exe", false),
        ("Blue Archive", false),
        ("", false),
    ] {
        assert_eq!(game_image(&path.encode_utf16().collect::<Vec<_>>()), ok);
    }
    let host = Process::open(unsafe { GetCurrentProcessId() }).unwrap();
    assert!(host.alive());
    assert!(!host.is_game());
    assert!(Process::open(0).is_err());
}

#[test]
fn returning_before_the_pump_wakes_does_not_erase_focus_loss() {
    TARGET_WINDOW.with(|v| v.set(42));
    unsafe {
        foreground_proc(0, 3, 42, 0, 0, 0, 0);
        assert!(!LOST_FOCUS.with(Cell::get));
        foreground_proc(0, 3, 52, 0, 0, 0, 0);
        foreground_proc(0, 3, 42, 0, 0, 0, 0);
    }
    assert!(LOST_FOCUS.with(Cell::get));
    TARGET_WINDOW.with(|v| v.set(0));
    LOST_FOCUS.with(|v| v.set(false));
    FOREGROUND_CHANGED.with(|v| v.set(false));
}

#[cfg(test)]
#[test]
#[ignore = "desktop check: own off-screen window and process-scoped WinEvent hook"]
fn desktop_location_changes_reach_the_game_watcher() {
    #[link(name = "user32")]
    extern "system" {
        fn CreateWindowExW(
            ex: u32,
            class: *const u16,
            title: *const u16,
            style: u32,
            x: i32,
            y: i32,
            width: i32,
            height: i32,
            parent: Handle,
            menu: Handle,
            module: Handle,
            param: *const c_void,
        ) -> Handle;
        fn SetWindowPos(
            hwnd: Handle,
            after: Handle,
            x: i32,
            y: i32,
            width: i32,
            height: i32,
            flags: u32,
        ) -> i32;
        fn DestroyWindow(hwnd: Handle) -> i32;
    }
    struct TestWindow(Handle);
    impl Drop for TestWindow {
        fn drop(&mut self) {
            unsafe {
                DestroyWindow(self.0);
            }
        }
    }
    assert_eq!(size_of::<MonitorInfo>(), 40);
    let class: Vec<_> = "STATIC".encode_utf16().chain([0]).collect();
    // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, WS_POPUP | WS_VISIBLE.
    let window = TestWindow(unsafe {
        CreateWindowExW(
            0x08000080,
            class.as_ptr(),
            ptr::null(),
            0x90000000,
            -30000,
            -30000,
            100,
            100,
            0,
            0,
            0,
            ptr::null(),
        )
    });
    let hwnd = window.0;
    assert_ne!(hwnd, 0);
    let mut watch = LocationWatch::default();
    watch.follow(unsafe { GetCurrentProcessId() });
    assert_ne!(watch.hook, 0);
    TARGET_WINDOW.with(|v| v.set(hwnd));
    for (x, width) in [(-30000, 180), (-29900, 180)] {
        let before = geometry(hwnd).unwrap();
        TARGET_BOUNDS.with(|v| v.set(Some(before)));
        GEOMETRY_CHANGED.with(|v| v.set(false));
        unsafe {
            foreground_proc(0, EVENT_OBJECT_LOCATIONCHANGE, hwnd, 0, 0, 0, 0);
            assert!(!GEOMETRY_CHANGED.with(Cell::get));
            assert_ne!(SetWindowPos(hwnd, 0, x, -30000, width, 100, 0x14), 0);
        }
        assert_ne!(geometry(hwnd), Some(before));
        assert_eq!(geometry(hwnd).unwrap().client, [x, -30000, width, 100]);
        let until = Instant::now() + Duration::from_secs(2);
        let mut msg = Msg::default();
        while Instant::now() < until && !GEOMETRY_CHANGED.with(Cell::get) {
            unsafe {
                MsgWaitForMultipleObjectsEx(0, ptr::null(), 20, 0x04ff, 4);
                while PeekMessageW(&mut msg, 0, 0, 0, 1) != 0 {
                    TranslateMessage(&msg);
                    DispatchMessageW(&msg);
                }
            }
        }
        assert!(GEOMETRY_CHANGED.with(Cell::get));
    }
    // A framed window must exclude its title bar and resize borders.
    let framed = TestWindow(unsafe {
        CreateWindowExW(
            0x08000080,
            class.as_ptr(),
            ptr::null(),
            0x00cf0000,
            -30000,
            -30000,
            640,
            480,
            0,
            0,
            0,
            ptr::null(),
        )
    });
    assert_ne!(framed.0, 0);
    let bounds = geometry(framed.0).unwrap();
    let [x, y, width, height] = bounds.client;
    assert!(x >= bounds.window[0] && y > bounds.window[1]);
    assert!(width <= bounds.window[2] - bounds.window[0]);
    assert!(height < bounds.window[3] - bounds.window[1]);
    assert!(!crate::worker::inside_client(bounds.client, (x, y - 1)));
}

// Exercise the exported ABI and cross-thread copy without hooks or SendInput.
#[test]
fn diagnostics_abi_copies_only_valid_snapshots() {
    use crate::abi::kh_diagnostics;
    use crate::trace::{Entry, LIMIT};
    let shared = Arc::new(Shared::default());
    let wake = Arc::new(Wake(unsafe {
        CreateEventW(ptr::null(), 0, 0, ptr::null())
    }));
    assert_ne!(wake.0, 0);
    let state = Arc::clone(&shared);
    let signal = Arc::clone(&wake);
    let pump = thread::spawn(move || {
        let mut worker = Worker::new(
            Windows {
                module: 0,
                mouse_hook: 0,
                wake: 0,
                clock: Instant::now(),
                game: None,
            },
            [false; 256],
            Arc::clone(&state),
            false,
        );
        while !state.quit.load(Ordering::Acquire) {
            unsafe {
                WaitForSingleObject(signal.0, 100);
            }
            loop {
                let Some(command) = state.commands.lock().unwrap().pop_front() else {
                    break;
                };
                let enabling = matches!(&command, Command::Diagnostics(1, _));
                worker.command(command);
                if enabling {
                    assert_eq!(
                        send_result(22, 27, 2, 1, 5, Error::Keyboard),
                        Err(Error::Keyboard(5))
                    );
                    assert_eq!(send_result(27, 0, 1, 1, 0, Error::Mouse), Ok(()));
                }
            }
        }
    });
    let runtime = Runtime {
        shared,
        wake,
        thread: Some(pump),
    };
    let mut buf = vec![Entry::default(); LIMIT];
    let cap = LIMIT as i32;
    unsafe {
        assert_eq!(kh_diagnostics(&runtime, 3, buf.as_mut_ptr(), cap), -2);
        assert_eq!(kh_diagnostics(&runtime, 1, ptr::null_mut(), 0), 0);
        assert_eq!(kh_diagnostics(&runtime, 3, ptr::null_mut(), cap), -1);
        assert_eq!(kh_diagnostics(&runtime, 3, buf.as_mut_ptr(), cap - 1), -1);
        assert_eq!(kh_diagnostics(&runtime, 3, buf.as_mut_ptr(), cap), 2);
        assert_eq!((buf[0].code, buf[0].data), (22, [27, 1, 2, 5]));
        assert_eq!((buf[1].code, buf[1].data), (27, [0, 1, 1, 0]));
        assert_eq!(kh_diagnostics(&runtime, 2, ptr::null_mut(), 0), 0);
        assert_eq!(kh_diagnostics(&runtime, 3, buf.as_mut_ptr(), cap), 0);
        assert_eq!(kh_diagnostics(&runtime, 0, ptr::null_mut(), 0), 0);
        assert_eq!(kh_diagnostics(&runtime, 3, buf.as_mut_ptr(), cap), -2);
    }
}

// Verify real hook attachment on a private, non-interactive desktop. No desktop
// switch, user input, SendInput, or macro plan is involved.
#[test]
#[ignore = "optional Win32 test: requires permission to create a private desktop"]
fn mouse_hook_reopens_on_private_desktop() {
    #[link(name = "user32")]
    extern "system" {
        fn CreateDesktopW(
            name: *const u16,
            device: *const u16,
            mode: *mut c_void,
            flags: u32,
            rights: u32,
            security: *mut c_void,
        ) -> Handle;
        fn SetThreadDesktop(desktop: Handle) -> i32;
        fn GetThreadDesktop(thread_id: u32) -> Handle;
        fn CloseDesktop(desktop: Handle) -> i32;
    }
    #[link(name = "kernel32")]
    extern "system" {
        fn GetCurrentThreadId() -> u32;
    }
    struct Desktop(Handle, Handle);
    impl Drop for Desktop {
        fn drop(&mut self) {
            unsafe {
                SetThreadDesktop(self.0);
                CloseDesktop(self.1);
            }
        }
    }
    let tid = unsafe { GetCurrentThreadId() };
    let original = unsafe { GetThreadDesktop(tid) };
    assert_ne!(original, 0);
    let name: Vec<u16> = format!("KeyHoldTest-{}-{tid}", unsafe { GetCurrentProcessId() })
        .encode_utf16()
        .chain([0])
        .collect();
    let handle = unsafe {
        CreateDesktopW(
            name.as_ptr(),
            ptr::null(),
            ptr::null_mut(),
            0,
            0x8b,
            ptr::null_mut(),
        )
    };
    assert_ne!(handle, 0, "{}", std::io::Error::last_os_error());
    let _private = Desktop(original, handle);
    assert_ne!(
        unsafe { SetThreadDesktop(handle) },
        0,
        "{}",
        std::io::Error::last_os_error()
    );
    let mut module = 0;
    assert_ne!(
        unsafe { GetModuleHandleExW(0x6, mouse_proc as *const () as *const u16, &mut module) },
        0
    );
    let mut platform = Windows {
        module,
        mouse_hook: 0,
        wake: 0,
        clock: Instant::now(),
        game: None,
    };
    for _ in 0..100 {
        assert_eq!(platform.set_mouse_hook(true), Ok(true));
        assert_eq!(platform.set_mouse_hook(true), Ok(false));
        assert_ne!(platform.mouse_hook, 0);
        assert_eq!(platform.set_mouse_hook(false), Ok(true));
        assert_eq!(platform.mouse_hook, 0);
    }
}
