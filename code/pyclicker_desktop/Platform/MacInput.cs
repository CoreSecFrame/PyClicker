using System.Drawing;
using System.Runtime.InteropServices;

namespace PyClickerRecorder;

internal sealed class MacInput : DesktopInput
{
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string ApplicationServices = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const ulong EmulatedEvent = 0x5059434c;
    private const int UserDataField = 42;
    private const ulong ShiftFlag = 1UL << 17, ControlFlag = 1UL << 18, AltFlag = 1UL << 19, MetaFlag = 1UL << 20;
    private const int LeftDown = 1, LeftUp = 2, RightDown = 3, RightUp = 4, MouseMoved = 5,
        LeftDragged = 6, RightDragged = 7, KeyDown = 10, KeyUp = 11, ScrollWheel = 22,
        OtherDown = 25, OtherUp = 26, OtherDragged = 27;
    private readonly EventCallback _callback;
    private nint _tap, _source, _runLoop, _runLoopMode;
    private ulong _modifiers;
    private bool _suppressesHotkeys;
    private int _clickCount;
    private Point _lastClickPosition;
    private string? _lastButton;
    private long _lastClickTime = -1000;

    public MacInput() => _callback = OnEvent;

    public override void StartListening()
    {
        if (_tap != 0) return;
        if (!CGPreflightListenEventAccess() && !CGRequestListenEventAccess())
            throw new InvalidOperationException("Enable PyClicker in System Settings → Privacy & Security → Input Monitoring, then reopen it.");

        ulong events = 0;
        foreach (int type in new[] { LeftDown, LeftUp, RightDown, RightUp, MouseMoved, LeftDragged, RightDragged,
                     KeyDown, KeyUp, ScrollWheel, OtherDown, OtherUp, OtherDragged })
            events |= 1UL << type;
        if (CGPreflightPostEventAccess()) _tap = CGEventTapCreate(1, 0, 0, events, _callback, 0);
        _suppressesHotkeys = _tap != 0;
        if (_tap == 0) _tap = CGEventTapCreate(1, 0, 1, events, _callback, 0);
        if (_tap == 0) throw new InvalidOperationException("Could not start the macOS global input monitor. Check Input Monitoring permissions.");
        _source = CFMachPortCreateRunLoopSource(0, _tap, 0);
        if (_source == 0)
        {
            Dispose();
            throw new InvalidOperationException("Could not start the macOS input event loop.");
        }
        _runLoop = CFRunLoopGetMain();
        _runLoopMode = CreateString("kCFRunLoopCommonModes");
        CFRunLoopAddSource(_runLoop, _source, _runLoopMode);
        CGEventTapEnable(_tap, true);
    }

    public override void CheckPlayback()
    {
        if (!CGPreflightPostEventAccess() && !CGRequestPostEventAccess())
            throw new InvalidOperationException("Enable PyClicker in System Settings → Privacy & Security → Accessibility to play macros.");
    }

    private nint OnEvent(nint proxy, int type, nint input, nint context)
    {
        if (type is -2 or -1)
        {
            CGEventTapEnable(_tap, true);
            return input;
        }
        if (CGEventGetIntegerValueField(input, UserDataField) == (long)EmulatedEvent) return input;

        long timestamp = (long)(CGEventGetTimestamp(input) / 1_000_000);
        if (type is KeyDown or KeyUp)
        {
            int code = (int)CGEventGetIntegerValueField(input, 9);
            if (!VirtualKeys.TryGetValue(code, out int key)) return input;
            if (key is KeyCodes.F6 or KeyCodes.F7)
            {
                if (type == KeyDown && CGEventGetIntegerValueField(input, 8) == 0) EmitHotkey(key);
                return _suppressesHotkeys ? 0 : input;
            }
            if (!IsCapturing) return input;
            ulong flags = CGEventGetFlags(input);
            Emit(new KeyAction
            {
                Key = key, State = type == KeyDown ? "Press" : "Release",
                Modifiers = KeyCodes.Modifiers((flags & ShiftFlag) != 0, (flags & ControlFlag) != 0,
                    (flags & AltFlag) != 0, (flags & MetaFlag) != 0)
            }, timestamp);
            return input;
        }

        if (!IsCapturing) return input;
        var location = CGEventGetLocation(input);
        var position = new Point((int)Math.Round(location.X), (int)Math.Round(location.Y));
        switch (type)
        {
            case MouseMoved or LeftDragged or RightDragged or OtherDragged:
                Emit(new MouseMoveAction { Position = position }, timestamp);
                break;
            case ScrollWheel:
                int amount = (int)CGEventGetIntegerValueField(input, 11);
                if (amount != 0) Emit(new MouseScrollAction { Position = position, Amount = amount * 120 }, timestamp);
                break;
            case LeftDown or LeftUp or RightDown or RightUp or OtherDown or OtherUp:
                string? button = type switch
                {
                    LeftDown or LeftUp => "Left",
                    RightDown or RightUp => "Right",
                    _ => CGEventGetIntegerValueField(input, 3) switch { 2 => "Middle", 3 => "XButton1", 4 => "XButton2", _ => null }
                };
                if (button != null)
                    Emit(new MouseClickAction { Position = position, Button = button,
                        State = type is LeftDown or RightDown or OtherDown ? "Down" : "Up" }, timestamp);
                break;
        }
        return input;
    }

    public override void Move(Point position, string? heldButton)
    {
        int button = ButtonNumber(heldButton);
        int type = button switch { 0 => LeftDragged, 1 => RightDragged, >= 2 => OtherDragged, _ => MouseMoved };
        Post(CGEventCreateMouseEvent(0, type, new(position.X, position.Y), Math.Max(button, 0)));
    }

    public override void Click(Point position, string button, bool down)
    {
        int number = ButtonNumber(button);
        if (number < 0) return;
        int type = number switch { 0 => down ? LeftDown : LeftUp, 1 => down ? RightDown : RightUp, _ => down ? OtherDown : OtherUp };
        if (down)
        {
            long now = Environment.TickCount64;
            var delta = position - (Size)_lastClickPosition;
            double interval = SendDouble(objc_getClass("NSEvent"), sel_registerName("doubleClickInterval"));
            _clickCount = now - _lastClickTime <= interval * 1000 && _lastButton == button &&
                          Math.Abs(delta.X) <= 4 && Math.Abs(delta.Y) <= 4 ? _clickCount + 1 : 1;
            _lastClickPosition = position;
            _lastClickTime = now;
            _lastButton = button;
        }
        var input = CGEventCreateMouseEvent(0, type, new(position.X, position.Y), number);
        if (input != 0)
        {
            CGEventSetIntegerValueField(input, 1, _clickCount);
            Post(input);
        }
    }

    public override void Scroll(Point position, int amount)
    {
        if (amount == 0) return;
        Move(position, null);
        int ticks = Math.Sign(amount) * (int)Math.Max(1, Math.Round(Math.Abs((long)amount) / 120.0));
        // The fixed-argument variant is safe on both Apple Silicon and Intel.
        var input = CGEventCreateScrollWheelEvent2(0, 1, 1, ticks, 0, 0);
        if (input != 0)
        {
            CGEventSetLocation(input, new(position.X, position.Y));
            Post(input);
        }
    }

    public override void Key(int key, bool pressed)
    {
        if (!NativeKeys.TryGetValue(key, out int code))
            throw new InvalidOperationException($"{KeyCodes.Name(key)} has no macOS equivalent.");
        ulong flag = key switch
        {
            KeyCodes.Shift or 0xa0 or 0xa1 => ShiftFlag,
            KeyCodes.Control or 0xa2 or 0xa3 => ControlFlag,
            KeyCodes.Alt or KeyCodes.AltGr or 0xa4 or 0xa5 => AltFlag,
            KeyCodes.Meta or 0x5c => MetaFlag,
            _ => 0
        };
        _modifiers = pressed ? _modifiers | flag : _modifiers & ~flag;
        Post(CGEventCreateKeyboardEvent(0, (ushort)code, pressed));
    }

    private void Post(nint input)
    {
        if (input == 0) throw new InvalidOperationException("macOS could not create the playback event.");
        try
        {
            CGEventSetFlags(input, CGEventGetFlags(input) | _modifiers);
            CGEventSetIntegerValueField(input, UserDataField, (long)EmulatedEvent);
            CGEventPost(0, input);
        }
        finally { CFRelease(input); }
    }

    public override string? ActiveWindowTitle()
    {
        nint workspace = Send(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
        nint front = Send(workspace, sel_registerName("frontmostApplication"));
        int pid = SendInt(front, sel_registerName("processIdentifier"));
        if (pid == 0) return null;
        EnsureWindowAccess();
        nint app = AXUIElementCreateApplication(pid);
        nint window = 0;
        try
        {
            window = CopyAttribute(app, "AXFocusedWindow");
            return ReadTitle(window);
        }
        finally
        {
            if (window != 0) CFRelease(window);
            if (app != 0) CFRelease(app);
        }
    }

    public override IReadOnlyList<DesktopWindow> Windows()
    {
        EnsureWindowAccess();
        nint workspace = Send(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
        nint applications = Send(workspace, sel_registerName("runningApplications"));
        var result = new List<DesktopWindow>();
        int count = SendInt(applications, sel_registerName("count"));
        for (int i = 0; i < count; i++)
        {
            nint process = SendAt(applications, sel_registerName("objectAtIndex:"), (nuint)i);
            if (SendInt(process, sel_registerName("activationPolicy")) != 0) continue;
            var name = ReadString(Send(process, sel_registerName("localizedName"))) ?? "";
            nint app = AXUIElementCreateApplication(SendInt(process, sel_registerName("processIdentifier")));
            nint windows = 0;
            try
            {
                windows = CopyAttribute(app, "AXWindows");
                if (windows == 0) continue;
                for (nint index = 0; index < CFArrayGetCount(windows); index++)
                {
                    var title = ReadTitle(CFArrayGetValueAtIndex(windows, index));
                    if (!string.IsNullOrEmpty(title)) result.Add(new(title, name));
                }
            }
            finally
            {
                if (windows != 0) CFRelease(windows);
                if (app != 0) CFRelease(app);
            }
        }
        return result.Distinct().OrderBy(window => window.Title).ToArray();
    }

    private static void EnsureWindowAccess()
    {
        if (!AXIsProcessTrusted())
            throw new InvalidOperationException("Enable PyClicker in System Settings → Privacy & Security → Accessibility to read window titles.");
    }

    private static string? ReadTitle(nint window)
    {
        nint title = CopyAttribute(window, "AXTitle");
        if (title == 0) return null;
        try { return ReadString(title); }
        finally { CFRelease(title); }
    }

    private static nint CopyAttribute(nint element, string name)
    {
        if (element == 0) return 0;
        nint attribute = CreateString(name);
        try { return AXUIElementCopyAttributeValue(element, attribute, out nint value) == 0 ? value : 0; }
        finally { CFRelease(attribute); }
    }

    private static nint CreateString(string value) => CFStringCreateWithCString(0, value, 0x08000100);

    private static string? ReadString(nint value)
    {
        if (value == 0) return null;
        var bytes = new byte[checked((int)CFStringGetLength(value) * 4 + 1)];
        return CFStringGetCString(value, bytes, bytes.Length, 0x08000100)
            ? System.Text.Encoding.UTF8.GetString(bytes, 0, Array.IndexOf(bytes, (byte)0)) : null;
    }

    public override void Dispose()
    {
        if (_source != 0)
        {
            CFRunLoopRemoveSource(_runLoop, _source, _runLoopMode);
            CFRelease(_runLoopMode);
            CFRelease(_source);
            _source = 0;
        }
        if (_tap != 0)
        {
            CGEventTapEnable(_tap, false);
            CFMachPortInvalidate(_tap);
            CFRelease(_tap);
            _tap = 0;
        }
    }

    private static int ButtonNumber(string? button) => button?.ToLowerInvariant() switch
    {
        "left" => 0, "right" => 1, "middle" => 2, "xbutton1" => 3, "xbutton2" => 4, _ => -1
    };

    // Apple virtual key codes identify physical keys, including on ISO layouts.
    private static readonly Dictionary<int, int> VirtualKeys = new()
    {
        [0x00] = 'A', [0x01] = 'S', [0x02] = 'D', [0x03] = 'F', [0x04] = 'H', [0x05] = 'G',
        [0x06] = 'Z', [0x07] = 'X', [0x08] = 'C', [0x09] = 'V', [0x0a] = 0xe2, [0x0b] = 'B',
        [0x0c] = 'Q', [0x0d] = 'W', [0x0e] = 'E', [0x0f] = 'R', [0x10] = 'Y', [0x11] = 'T',
        [0x12] = '1', [0x13] = '2', [0x14] = '3', [0x15] = '4', [0x16] = '6', [0x17] = '5',
        [0x18] = 0xbb, [0x19] = '9', [0x1a] = '7', [0x1b] = 0xbd, [0x1c] = '8', [0x1d] = '0',
        [0x1e] = 0xdd, [0x1f] = 'O', [0x20] = 'U', [0x21] = 0xdb, [0x22] = 'I', [0x23] = 'P',
        [0x24] = 0x0d, [0x25] = 'L', [0x26] = 'J', [0x27] = 0xde, [0x28] = 'K', [0x29] = 0xba,
        [0x2a] = 0xdc, [0x2b] = 0xbc, [0x2c] = 0xbf, [0x2d] = 'N', [0x2e] = 'M', [0x2f] = 0xbe,
        [0x30] = 0x09, [0x31] = 0x20, [0x32] = 0xc0, [0x33] = 0x08, [0x35] = 0x1b,
        [0x41] = 0x6e, [0x43] = 0x6a, [0x45] = 0x6b, [0x47] = 0x0c, [0x4b] = 0x6f, [0x4c] = 0x0d,
        [0x4e] = 0x6d, [0x51] = 0xbb, [0x52] = 0x60, [0x53] = 0x61, [0x54] = 0x62, [0x55] = 0x63,
        [0x56] = 0x64, [0x57] = 0x65, [0x58] = 0x66, [0x59] = 0x67, [0x5b] = 0x68, [0x5c] = 0x69,
        [0x60] = 0x74, [0x61] = KeyCodes.F6, [0x62] = KeyCodes.F7, [0x63] = 0x72, [0x64] = 0x77,
        [0x65] = 0x78, [0x6d] = 0x79, [0x67] = 0x7a, [0x6f] = 0x7b, [0x69] = 0x7c, [0x6b] = 0x7d,
        [0x71] = 0x7e, [0x6a] = 0x7f, [0x40] = 0x80, [0x4f] = 0x81, [0x50] = 0x82, [0x5a] = 0x83,
        [0x72] = 0x2d, [0x73] = 0x24, [0x74] = 0x21, [0x75] = 0x2e, [0x76] = 0x73, [0x77] = 0x23,
        [0x78] = 0x71, [0x79] = 0x22, [0x7a] = 0x70, [0x7b] = 0x25, [0x7c] = 0x27, [0x7d] = 0x28, [0x7e] = 0x26
    };

    private static readonly Dictionary<int, int> NativeKeys = MakeNativeKeys();

    private static Dictionary<int, int> MakeNativeKeys()
    {
        var keys = VirtualKeys.GroupBy(pair => pair.Value).ToDictionary(group => group.Key, group => group.First().Key);
        keys[KeyCodes.Shift] = keys[0xa0] = 0x38;
        keys[KeyCodes.Control] = keys[0xa2] = 0x3b;
        keys[KeyCodes.Alt] = keys[0xa4] = 0x3a;
        keys[KeyCodes.Meta] = 0x37;
        keys[0x5c] = 0x36;
        keys[0xa1] = 0x3c;
        keys[0xa3] = 0x3e;
        keys[KeyCodes.AltGr] = keys[0xa5] = 0x3d;
        keys[0x14] = 0x39;
        return keys;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct CGPoint(double X, double Y);
    private delegate nint EventCallback(nint proxy, int type, nint input, nint context);

    [DllImport(CoreGraphics)] [return: MarshalAs(UnmanagedType.U1)] private static extern bool CGPreflightListenEventAccess();
    [DllImport(CoreGraphics)] [return: MarshalAs(UnmanagedType.U1)] private static extern bool CGRequestListenEventAccess();
    [DllImport(CoreGraphics)] [return: MarshalAs(UnmanagedType.U1)] private static extern bool CGPreflightPostEventAccess();
    [DllImport(CoreGraphics)] [return: MarshalAs(UnmanagedType.U1)] private static extern bool CGRequestPostEventAccess();
    [DllImport(CoreGraphics)] private static extern nint CGEventTapCreate(int location, int placement, int options, ulong mask, EventCallback callback, nint context);
    [DllImport(CoreGraphics)] private static extern void CGEventTapEnable(nint tap, [MarshalAs(UnmanagedType.U1)] bool enable);
    [DllImport(CoreGraphics)] private static extern long CGEventGetIntegerValueField(nint input, int field);
    [DllImport(CoreGraphics)] private static extern void CGEventSetIntegerValueField(nint input, int field, long value);
    [DllImport(CoreGraphics)] private static extern ulong CGEventGetTimestamp(nint input);
    [DllImport(CoreGraphics)] private static extern ulong CGEventGetFlags(nint input);
    [DllImport(CoreGraphics)] private static extern void CGEventSetFlags(nint input, ulong flags);
    [DllImport(CoreGraphics)] private static extern CGPoint CGEventGetLocation(nint input);
    [DllImport(CoreGraphics)] private static extern void CGEventSetLocation(nint input, CGPoint location);
    [DllImport(CoreGraphics)] private static extern nint CGEventCreateKeyboardEvent(nint source, ushort key, [MarshalAs(UnmanagedType.U1)] bool down);
    [DllImport(CoreGraphics)] private static extern nint CGEventCreateMouseEvent(nint source, int type, CGPoint point, int button);
    [DllImport(CoreGraphics)] private static extern nint CGEventCreateScrollWheelEvent2(nint source, int units, uint wheelCount, int wheel1, int wheel2, int wheel3);
    [DllImport(CoreGraphics)] private static extern void CGEventPost(int location, nint input);

    [DllImport(CoreFoundation)] private static extern nint CFMachPortCreateRunLoopSource(nint allocator, nint port, nint order);
    [DllImport(CoreFoundation)] private static extern void CFMachPortInvalidate(nint port);
    [DllImport(CoreFoundation)] private static extern nint CFRunLoopGetMain();
    [DllImport(CoreFoundation)] private static extern void CFRunLoopAddSource(nint loop, nint source, nint mode);
    [DllImport(CoreFoundation)] private static extern void CFRunLoopRemoveSource(nint loop, nint source, nint mode);
    [DllImport(CoreFoundation)] private static extern void CFRelease(nint value);
    [DllImport(CoreFoundation)] private static extern nint CFArrayGetCount(nint array);
    [DllImport(CoreFoundation)] private static extern nint CFArrayGetValueAtIndex(nint array, nint index);
    [DllImport(CoreFoundation)] private static extern nint CFStringCreateWithCString(nint allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, uint encoding);
    [DllImport(CoreFoundation)] private static extern nint CFStringGetLength(nint value);
    [DllImport(CoreFoundation)] [return: MarshalAs(UnmanagedType.U1)] private static extern bool CFStringGetCString(nint value, byte[] bytes, nint size, uint encoding);

    [DllImport(ApplicationServices)] [return: MarshalAs(UnmanagedType.U1)] private static extern bool AXIsProcessTrusted();
    [DllImport(ApplicationServices)] private static extern nint AXUIElementCreateApplication(int pid);
    [DllImport(ApplicationServices)] private static extern int AXUIElementCopyAttributeValue(nint element, nint attribute, out nint value);

    [DllImport(ObjC)] private static extern nint objc_getClass(string name);
    [DllImport(ObjC)] private static extern nint sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Send(nint receiver, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint SendAt(nint receiver, nint selector, nuint index);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern int SendInt(nint receiver, nint selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern double SendDouble(nint receiver, nint selector);
}
