using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Threading;

namespace PyClickerRecorder;

internal sealed class X11Input : DesktopInput
{
    private const string X11 = "libX11.so.6";
    private const string Xtst = "libXtst.so.6";
    private const ushort AnyModifier = 1 << 15;
    private const int KeyPress = 2, KeyRelease = 3, ButtonPress = 4, ButtonRelease = 5, Motion = 6;
    private readonly RecordCallback _callback;
    private readonly HashSet<int> _pressedHotkeys = [];
    private readonly HashSet<byte> _modifierKeys = [];
    private readonly List<byte> _grabbedKeys = [];
    private readonly DispatcherTimer _poll;
    private nint _control, _recording;
    private nuint _context, _root;
    private bool _canPlay;
    private long _lastReleaseTime = -1;
    private int _lastReleaseKey;
    private Point _pointer;
    private uint _previousTime;
    private long _timestamp;

    public X11Input()
    {
        _callback = OnRecord;
        _poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(8) };
        _poll.Tick += (_, _) => ReadReplies();
    }

    private void OpenDisplay()
    {
        if (_control != 0) return;
        if (Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") == "wayland" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            throw new InvalidOperationException("Global input requires an X11 desktop session. Sign in to an Xorg session and reopen PyClicker.");

        _control = XOpenDisplay(0);
        if (_control == 0) throw new InvalidOperationException("Could not connect to the X11 desktop.");
        _root = XDefaultRootWindow(_control);
    }

    public override void StartListening()
    {
        if (_context != 0) return;
        OpenDisplay();
        if (XRecordQueryVersion(_control, out _, out _) == 0)
            throw new InvalidOperationException("The X11 server does not provide the RECORD extension.");

        _recording = XOpenDisplay(0);
        if (_recording == 0) throw new InvalidOperationException("Could not open the X11 recording connection.");
        var range = XRecordAllocRange();
        try
        {
            if (range == 0) throw new InvalidOperationException("Could not allocate an X11 recording range.");
            var recordRange = new RecordRange { FirstDeviceEvent = KeyPress, LastDeviceEvent = Motion };
            Marshal.StructureToPtr(recordRange, range, false);
            nuint allClients = 3;
            _context = XRecordCreateContext(_control, 0, ref allClients, 1, ref range, 1);
            XSync(_control, 0);
            if (_context == 0 || XRecordEnableContextAsync(_recording, _context, _callback, 0) == 0)
                throw new InvalidOperationException("Could not start X11 recording.");
            _pointer = PointerPosition();
            ReadInitialModifiers();
            GrabHotkey(KeyCodes.F6);
            GrabHotkey(KeyCodes.F7);
            _poll.Start();
        }
        catch
        {
            CloseRecording();
            throw;
        }
        finally
        {
            if (range != 0) XFree(range);
        }
    }

    public override void CheckPlayback()
    {
        OpenDisplay();
        if (_canPlay) return;
        _canPlay = XTestQueryExtension(_control, out _, out _, out _, out _) != 0;
        if (!_canPlay) throw new InvalidOperationException("The X11 server does not provide the XTEST extension.");
    }

    private void OnRecord(nint closure, nint payload)
    {
        try
        {
            var data = Marshal.PtrToStructure<InterceptData>(payload);
            if (data.Category != 0 || data.Data == 0 || data.ClientSwapped != 0) return;
            for (nuint offset = 0; offset + 8 <= data.Length; offset += 8)
                ReadEvent(data.Data + (nint)(offset * 4));
        }
        finally
        {
            XRecordFreeData(payload);
        }
    }

    private void ReadEvent(nint data)
    {
        int type = Marshal.ReadByte(data) & 0x7f;
        byte detail = Marshal.ReadByte(data, 1);
        uint time = (uint)Marshal.ReadInt32(data, 4);
        _timestamp += unchecked(time - _previousTime);
        _previousTime = time;
        if (type is KeyPress or KeyRelease)
        {
            nuint symbol = XkbKeycodeToKeysym(_control, detail, 0, 0);
            int key = ToVirtual(symbol);
            if (key == 0) return;
            if (KeyCodes.IsModifier(key) || symbol is 0xffe7 or 0xffe8 or 0xff7e or 0xfe03)
            {
                if (type == KeyPress) _modifierKeys.Add(detail);
                else _modifierKeys.Remove(detail);
                return;
            }
            if (key is KeyCodes.F6 or KeyCodes.F7)
            {
                // X11 auto-repeat can deliver a release/press pair with the same timestamp.
                if (type == KeyRelease)
                {
                    _pressedHotkeys.Remove(key);
                    _lastReleaseTime = time;
                    _lastReleaseKey = key;
                }
                else if (_pressedHotkeys.Add(key) && (_lastReleaseTime != time || _lastReleaseKey != key))
                {
                    EmitHotkey(key);
                }
                return;
            }
            if (!IsCapturing) return;
            var modifiers = KeyCodes.Modifiers(
                Down(0xffe1) || Down(0xffe2), Down(0xffe3) || Down(0xffe4),
                Down(0xffe9) || Down(0xffea), Down(0xffeb) || Down(0xffec) || Down(0xffe7) || Down(0xffe8));
            if (Down(0xfe03) || Down(0xff7e)) modifiers.Add("AltGr");
            Emit(new KeyAction { Key = key, State = type == KeyPress ? "Press" : "Release", Modifiers = modifiers }, _timestamp);
            return;
        }

        if (type == Motion)
        {
            _pointer = new(Marshal.ReadInt16(data, 20), Marshal.ReadInt16(data, 22));
            if (IsCapturing) Emit(new MouseMoveAction { Position = _pointer }, _timestamp);
            return;
        }

        if (!IsCapturing || type is not (ButtonPress or ButtonRelease)) return;
        // XRecord reports root coordinates in motion events. Button events only carry the button number and time.
        if (detail is 4 or 5)
        {
            if (type == ButtonPress)
                Emit(new MouseScrollAction { Position = _pointer, Amount = detail == 4 ? 120 : -120 }, _timestamp);
            return;
        }
        string? button = detail switch { 1 => "Left", 2 => "Middle", 3 => "Right", 8 => "XButton1", 9 => "XButton2", _ => null };
        if (button != null)
            Emit(new MouseClickAction { Position = _pointer, Button = button, State = type == ButtonPress ? "Down" : "Up" }, _timestamp);
    }

    private Point PointerPosition()
    {
        XQueryPointer(_control, _root, out _, out _, out int x, out int y, out _, out _, out _);
        return new Point(x, y);
    }

    private bool Down(nuint symbol) => _modifierKeys.Contains(XKeysymToKeycode(_control, symbol));

    private unsafe void ReadInitialModifiers()
    {
        byte* keys = stackalloc byte[32];
        XQueryKeymap(_control, keys);
        _modifierKeys.Clear();
        for (int key = 8; key <= byte.MaxValue; key++)
            if ((keys[key / 8] & (1 << (key % 8))) != 0) _modifierKeys.Add((byte)key);
    }

    private void GrabHotkey(int key)
    {
        byte code = XKeysymToKeycode(_control, ToSymbol(key));
        if (code == 0) return;
        try
        {
            nint connection = XGetXCBConnection(_control);
            if (connection == 0) return;
            uint sequence = xcb_grab_key_checked(connection, 0, (uint)_root, AnyModifier, code, 1, 1);
            nint error = xcb_request_check(connection, sequence);
            if (error == 0) _grabbedKeys.Add(code);
            else free(error); // Another X11 client may have grabbed the key already.
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    private unsafe void ReadReplies()
    {
        XRecordProcessReplies(_recording);
        if (_grabbedKeys.Count == 0) return;
        nint* input = stackalloc nint[24]; // XEvent is a native union with long pad[24].
        while (XCheckTypedEvent(_control, KeyPress, input) != 0) { }
        while (XCheckTypedEvent(_control, KeyRelease, input) != 0) { }
    }

    public override void Move(Point position, string? heldButton)
    {
        XTestFakeMotionEvent(_control, -1, position.X, position.Y, 0);
        XFlush(_control);
    }

    public override void Click(Point position, string button, bool down)
    {
        Move(position, null);
        uint number = button.ToLowerInvariant() switch { "left" => 1, "middle" => 2, "right" => 3, "xbutton1" => 8, "xbutton2" => 9, _ => 0 };
        if (number == 0) return;
        XTestFakeButtonEvent(_control, number, down ? 1 : 0, 0);
        XFlush(_control);
    }

    public override void Scroll(Point position, int amount)
    {
        if (amount == 0) return;
        Move(position, null);
        uint button = amount > 0 ? 4u : 5u;
        int ticks = (int)Math.Max(1, Math.Round(Math.Abs((long)amount) / 120.0));
        for (int i = 0; i < ticks; i++)
        {
            XTestFakeButtonEvent(_control, button, 1, 0);
            XTestFakeButtonEvent(_control, button, 0, 0);
        }
        XFlush(_control);
    }

    public override void Key(int key, bool pressed)
    {
        nuint symbol = ToSymbol(key);
        byte code = symbol == 0 ? (byte)0 : XKeysymToKeycode(_control, symbol);
        if (code == 0) throw new InvalidOperationException($"{KeyCodes.Name(key)} is unavailable in the current X11 keyboard layout.");
        XTestFakeKeyEvent(_control, code, pressed ? 1 : 0, 0);
        XFlush(_control);
    }

    public override string? ActiveWindowTitle()
    {
        OpenDisplay();
        var active = WindowProperty(_root, "_NET_ACTIVE_WINDOW").FirstOrDefault();
        if (active == 0) XGetInputFocus(_control, out active, out _);
        return active > 1 ? WindowTitle(active) : null;
    }

    public override IReadOnlyList<DesktopWindow> Windows()
    {
        OpenDisplay();
        return WindowProperty(_root, "_NET_CLIENT_LIST").Select(window =>
            new DesktopWindow(WindowTitle(window) ?? "", TextProperty(window, "WM_CLASS")?.Replace('\0', ' ').Trim() ?? ""))
            .Where(window => window.Title.Length != 0).Distinct().OrderBy(window => window.Title).ToArray();
    }

    private string? WindowTitle(nuint window) => TextProperty(window, "_NET_WM_NAME") ?? TextProperty(window, "WM_NAME");

    private nuint[] WindowProperty(nuint window, string name)
    {
        var data = Property(window, name, out int format, out nuint count);
        if (data == 0) return [];
        try
        {
            if (format != 32) return [];
            var values = new nuint[(int)count];
            for (int i = 0; i < values.Length; i++) values[i] = (nuint)Marshal.ReadIntPtr(data, i * IntPtr.Size);
            return values;
        }
        finally { XFree(data); }
    }

    private string? TextProperty(nuint window, string name)
    {
        var data = Property(window, name, out int format, out nuint count);
        if (data == 0) return null;
        try
        {
            if (format != 8 || count == 0) return null;
            var bytes = new byte[(int)count];
            Marshal.Copy(data, bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(bytes).TrimEnd('\0');
        }
        finally { XFree(data); }
    }

    private nint Property(nuint window, string name, out int format, out nuint count)
    {
        var atom = XInternAtom(_control, name, 1);
        format = 0;
        count = 0;
        if (atom == 0) return 0;
        XGetWindowProperty(_control, window, atom, 0, 16384, 0, 0, out _, out format, out count, out _, out var data);
        return data;
    }

    private void CloseRecording()
    {
        _poll.Stop();
        foreach (byte key in _grabbedKeys) XUngrabKey(_control, key, AnyModifier, _root);
        _grabbedKeys.Clear();
        _pressedHotkeys.Clear();
        if (_context != 0)
        {
            XRecordFreeContext(_control, _context);
            XSync(_control, 0);
            _context = 0;
        }
        if (_recording != 0)
        {
            XCloseDisplay(_recording);
            _recording = 0;
        }
    }

    public override void Dispose()
    {
        CloseRecording();
        if (_control == 0) return;
        XCloseDisplay(_control);
        _control = 0;
    }

    private static readonly Dictionary<int, nuint> Symbols = new()
    {
        [0x08] = 0xff08, [0x09] = 0xff09, [0x0c] = 0xff0b, [0x0d] = 0xff0d, [0x13] = 0xff13,
        [0x14] = 0xffe5, [0x1b] = 0xff1b, [0x20] = 0x20, [0x21] = 0xff55, [0x22] = 0xff56,
        [0x23] = 0xff57, [0x24] = 0xff50, [0x25] = 0xff51, [0x26] = 0xff52, [0x27] = 0xff53,
        [0x28] = 0xff54, [0x2c] = 0xff61, [0x2d] = 0xff63, [0x2e] = 0xffff, [0x5d] = 0xff67,
        [0x6a] = 0xffaa, [0x6b] = 0xffab, [0x6c] = 0xffac, [0x6d] = 0xffad, [0x6e] = 0xffae, [0x6f] = 0xffaf,
        [0x90] = 0xff7f, [0x91] = 0xff14,
        [0xba] = ';', [0xbb] = '=', [0xbc] = ',', [0xbd] = '-', [0xbe] = '.', [0xbf] = '/',
        [0xc0] = '`', [0xdb] = '[', [0xdc] = '\\', [0xdd] = ']', [0xde] = '\'', [0xe2] = '<',
        [KeyCodes.AltGr] = 0xfe03, [KeyCodes.Shift] = 0xffe1, [KeyCodes.Control] = 0xffe3, [KeyCodes.Alt] = 0xffe9, [KeyCodes.Meta] = 0xffeb,
        [0x5c] = 0xffec, [0xa0] = 0xffe1, [0xa1] = 0xffe2, [0xa2] = 0xffe3, [0xa3] = 0xffe4,
        [0xa4] = 0xffe9, [0xa5] = 0xffea
    };
    private static readonly Dictionary<nuint, int> VirtualKeys = Symbols.GroupBy(pair => pair.Value)
        .ToDictionary(group => group.Key, group => group.First().Key);
    private static readonly nuint[] Keypad = [0xff9e, 0xff9c, 0xff99, 0xff9b, 0xff96, 0xff9d, 0xff98, 0xff95, 0xff97, 0xff9a];

    private static int ToVirtual(nuint symbol) => symbol switch
    {
        >= 'a' and <= 'z' => (int)symbol - ('a' - 'A'),
        >= 'A' and <= 'Z' or >= '0' and <= '9' => (int)symbol,
        >= 0xffbe and <= 0xffd5 => (int)symbol - 0xffbe + 0x70,
        >= 0xffb0 and <= 0xffb9 => (int)symbol - 0xffb0 + 0x60,
        0xff9f => 0x6e,
        0xff8d => 0x0d,
        0 => 0,
        _ => LookupVirtual(symbol)
    };

    private static int LookupVirtual(nuint symbol)
    {
        if (VirtualKeys.TryGetValue(symbol, out int key)) return key;
        int keypadIndex = Array.IndexOf(Keypad, symbol);
        return keypadIndex >= 0 ? 0x60 + keypadIndex : unchecked((int)((uint)symbol | 0x80000000u));
    }

    private static nuint ToSymbol(int key) => key switch
    {
        < 0 => (uint)key & 0x7fffffffu,
        >= 'A' and <= 'Z' => (nuint)(key + 'a' - 'A'),
        >= '0' and <= '9' => (nuint)key,
        >= 0x70 and <= 0x87 => (nuint)(key - 0x70 + 0xffbe),
        >= 0x60 and <= 0x69 => (nuint)(key - 0x60 + 0xffb0),
        _ => Symbols.GetValueOrDefault(key)
    };

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct RecordRange
    {
        [FieldOffset(18)] public byte FirstDeviceEvent;
        [FieldOffset(19)] public byte LastDeviceEvent;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InterceptData
    {
        public nuint Id, Time, Sequence;
        public int Category, ClientSwapped;
        public nint Data;
        public nuint Length;
    }

    private delegate void RecordCallback(nint closure, nint data);
    [DllImport(X11)] private static extern nint XOpenDisplay(nint name);
    [DllImport(X11)] private static extern int XCloseDisplay(nint display);
    [DllImport(X11)] private static extern int XFlush(nint display);
    [DllImport(X11)] private static extern int XSync(nint display, int discard);
    [DllImport(X11)] private static extern int XFree(nint pointer);
    [DllImport(X11)] private static extern nuint XDefaultRootWindow(nint display);
    [DllImport(X11)] private static extern int XQueryPointer(nint display, nuint window, out nuint root, out nuint child, out int x, out int y, out int wx, out int wy, out uint mask);
    [DllImport(X11)] private static extern unsafe int XQueryKeymap(nint display, byte* keys);
    [DllImport(X11)] private static extern nuint XkbKeycodeToKeysym(nint display, byte keycode, int group, int level);
    [DllImport(X11)] private static extern byte XKeysymToKeycode(nint display, nuint symbol);
    [DllImport(X11)] private static extern nuint XInternAtom(nint display, string name, int onlyIfExists);
    [DllImport(X11)] private static extern int XUngrabKey(nint display, int keycode, uint modifiers, nuint window);
    [DllImport(X11)] private static extern unsafe int XCheckTypedEvent(nint display, int type, nint* input);
    [DllImport("libX11-xcb.so.1")] private static extern nint XGetXCBConnection(nint display);
    [DllImport("libxcb.so.1")] private static extern uint xcb_grab_key_checked(nint connection, byte ownerEvents, uint window, ushort modifiers, byte key, byte pointerMode, byte keyboardMode);
    [DllImport("libxcb.so.1")] private static extern nint xcb_request_check(nint connection, uint sequence);
    [DllImport("libc.so.6")] private static extern void free(nint pointer);
    [DllImport(X11)] private static extern int XGetInputFocus(nint display, out nuint focus, out int revert);
    [DllImport(X11)] private static extern int XGetWindowProperty(nint display, nuint window, nuint property, nint offset, nint length, int delete, nuint type, out nuint actualType, out int format, out nuint count, out nuint remaining, out nint data);
    [DllImport(Xtst)] private static extern int XRecordQueryVersion(nint display, out int major, out int minor);
    [DllImport(Xtst)] private static extern nint XRecordAllocRange();
    [DllImport(Xtst)] private static extern nuint XRecordCreateContext(nint display, int flags, ref nuint clients, int clientCount, ref nint range, int rangeCount);
    [DllImport(Xtst)] private static extern int XRecordEnableContextAsync(nint display, nuint context, RecordCallback callback, nint closure);
    [DllImport(Xtst)] private static extern void XRecordProcessReplies(nint display);
    [DllImport(Xtst)] private static extern void XRecordFreeData(nint data);
    [DllImport(Xtst)] private static extern int XRecordFreeContext(nint display, nuint context);
    [DllImport(Xtst)] private static extern int XTestQueryExtension(nint display, out int events, out int errors, out int major, out int minor);
    [DllImport(Xtst)] private static extern int XTestFakeMotionEvent(nint display, int screen, int x, int y, nuint delay);
    [DllImport(Xtst)] private static extern int XTestFakeButtonEvent(nint display, uint button, int pressed, nuint delay);
    [DllImport(Xtst)] private static extern int XTestFakeKeyEvent(nint display, uint key, int pressed, nuint delay);
}
