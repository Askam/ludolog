using System.Runtime.InteropServices;
using System.Windows.Forms;
using Ludolog.Core;

namespace Ludolog.Agent;

/// <summary>
/// Signale qu'on se sert d'une manette, d'un volant ou d'un joystick, même si un autre programme est au premier plan.
/// Certaines manettes envoient jusqu'à 1000 messages par seconde sans qu'on y touche : l'écoute n'est ouverte
/// que par moments (voir IdleMonitor), et un message trop proche du précédent n'est pas lu.
/// </summary>
sealed unsafe class Controllers : NativeWindow, IDisposable
{
    const int WM_INPUT = 0xFF, MinInterval = 30; // ms entre deux lectures d'un même appareil
    static readonly ushort[] Usages = [4, 5, 8]; // joystick, manette, contrôleur multi-axes

    readonly Dictionary<nint, ControllerReader> _devices = [];
    byte[] _buffer = new byte[256];
    bool _listening;

    public event Action? Used;

    public Controllers() => CreateHandle(new CreateParams { Caption = "Ludolog.Controllers" });

    public void Listen(bool on)
    {
        if (on == _listening) return;
        const uint RIDEV_REMOVE = 1, RIDEV_INPUTSINK = 0x100;
        var list = stackalloc Native.RawInputDevice[Usages.Length];
        for (int i = 0; i < Usages.Length; i++)
            list[i] = new() { Page = 1, Usage = Usages[i], Flags = on ? RIDEV_INPUTSINK : RIDEV_REMOVE, Window = on ? Handle : 0 };
        if (!Native.RegisterRawInputDevices(list, (uint)Usages.Length, (uint)sizeof(Native.RawInputDevice)))
            throw new System.ComponentModel.Win32Exception();
        _listening = on;
        foreach (var d in _devices.Values) d.Reset();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_INPUT && _listening)
            try { if (Read(m.LParam)) Used?.Invoke(); }
            catch (Exception e) { Log.Error(e); }
        base.WndProc(ref m); // Windows y libère le message
    }

    bool Read(nint input)
    {
        const uint RID_INPUT = 0x10000003, RIM_TYPEHID = 2;
        const int Header = 24; // type, taille, appareil, wParam
        uint size = 0;
        Native.GetRawInputData(input, RID_INPUT, null, ref size, Header);
        if (size > _buffer.Length) _buffer = new byte[size];
        fixed (byte* p = _buffer)
        {
            size = (uint)_buffer.Length;
            if (Native.GetRawInputData(input, RID_INPUT, p, ref size, Header) is 0 or uint.MaxValue || *(uint*)p != RIM_TYPEHID) return false;
            nint id = *(nint*)(p + 8);
            if (!_devices.TryGetValue(id, out var device)) _devices[id] = device = new ControllerReader(id);
            long now = Environment.TickCount64;
            if (now - device.LastRead < MinInterval) return false;
            device.LastRead = now;
            int length = *(int*)(p + Header), count = *(int*)(p + Header + 4);
            return count > 0 && device.Moved(_buffer.AsSpan(Header + 8 + (count - 1) * length, length));
        }
    }

    public void Dispose()
    {
        try { Listen(false); } catch (Exception e) { Log.Error(e); }
        DestroyHandle();
    }
}

/// <summary>Compare les boutons et les axes d'un appareil à leur position au début de l'écoute.</summary>
sealed unsafe class ControllerReader
{
    /// <summary>Part de la course d'un axe à dépasser : un stick usé bouge tout seul de quelques pour cent.</summary>
    const float Deadzone = 0.1f;
    const int Sony = 0x054C, Nintendo = 0x057E;

    record struct Axis(int Bits, bool Signed, float Min, float Range);
    /// <summary>Contenu d'un type de message : ses axes et ses boutons, par numéro de donnée.</summary>
    sealed class Layout { public readonly Dictionary<int, Axis> Axes = []; public readonly HashSet<int> Buttons = []; }

    readonly byte[] _description = [];
    readonly int _vendor, _dataCount;
    readonly Dictionary<byte, Layout> _layouts = [];
    readonly Dictionary<byte, float[]> _start = [];
    bool _understood;

    public long LastRead;

    public ControllerReader(nint device)
    {
        const uint RIDI_PREPARSEDDATA = 0x20000005, RIDI_DEVICEINFO = 0x2000000B;
        var info = stackalloc int[8];
        info[0] = 32;
        uint size = 32;
        if (Native.GetRawInputDeviceInfoW(device, RIDI_DEVICEINFO, info, ref size) is not (0 or uint.MaxValue)) _vendor = info[2];

        size = 0;
        Native.GetRawInputDeviceInfoW(device, RIDI_PREPARSEDDATA, null, ref size);
        if (size == 0) return;
        _description = new byte[size];
        fixed (byte* d = _description)
        {
            if (Native.GetRawInputDeviceInfoW(device, RIDI_PREPARSEDDATA, d, ref size) is 0 or uint.MaxValue) return;
            var caps = stackalloc ushort[32]; // HIDP_CAPS
            if (Native.HidP_GetCaps(d, caps) != Native.HidSuccess) return;
            _dataCount = caps[25];
            ReadCaps(d, caps[23], true);
            ReadCaps(d, caps[24], false);
        }
    }

    /// <summary>Les données propres au fabricant (gyroscope, compteurs, batterie) changent sans arrêt : elles sont laissées de côté.</summary>
    void ReadCaps(byte* description, ushort count, bool buttons)
    {
        const int Size = 72; // HIDP_BUTTON_CAPS et HIDP_VALUE_CAPS
        if (count == 0) return;
        var all = new byte[count * Size];
        fixed (byte* start = all)
        {
            int status = buttons ? Native.HidP_GetButtonCaps(0, start, ref count, description) : Native.HidP_GetValueCaps(0, start, ref count, description);
            if (status != Native.HidSuccess) return;
            for (byte* c = start; c < start + count * Size; c += Size)
            {
                const ushort Desktop = 1, Simulation = 2, Button = 9;
                ushort page = *(ushort*)c;
                if (buttons ? page is not (Button or Desktop) : page is not (Desktop or Simulation)) continue;
                if (!_layouts.TryGetValue(c[2], out var layout)) _layouts[c[2]] = layout = new();
                int first = *(ushort*)(c + 68), last = c[12] != 0 ? *(ushort*)(c + 70) : first;
                int bits = *(ushort*)(c + 18), min = *(int*)(c + 40), max = *(int*)(c + 44);
                // Les manettes Xbox annoncent un maximum de 65535 que Windows rend par -1.
                var axis = max > min ? new Axis(bits, min < 0, min, (float)max - min) : new Axis(bits, false, 0, MathF.Pow(2, bits) - 1);
                for (int i = first; i <= last; i++)
                    if (buttons) layout.Buttons.Add(i); else layout.Axes[i] = axis;
            }
        }
    }

    public void Reset() => _start.Clear();

    /// <summary>Vrai si un bouton ou un axe a changé depuis le premier message de l'écoute.</summary>
    public bool Moved(ReadOnlySpan<byte> report)
    {
        if (report.IsEmpty) return false;
        var now = DecodeSpecial(_vendor, report) ?? Decode(report);
        // Message illisible : dans le doute, on préfère compter du temps en trop que d'en retirer à tort.
        if (now == null) return !_understood;
        _understood = true;
        return !_start.TryAdd(report[0], now) && Differs(_start[report[0]], now);
    }

    public static bool Differs(float[] a, float[] b)
    {
        for (int i = 0; i < a.Length; i++) if (Math.Abs(a[i] - b[i]) > Deadzone) return true;
        return false;
    }

    float[]? Decode(ReadOnlySpan<byte> report)
    {
        if (!_layouts.TryGetValue(report[0], out var layout) && !_layouts.TryGetValue(0, out layout)) return null;
        var result = new float[_dataCount];
        uint count = (uint)_dataCount;
        var data = new ulong[count]; // HIDP_DATA : numéro (16 bits), réservé (16 bits), valeur (32 bits)
        fixed (byte* d = _description, r = report)
        fixed (ulong* list = data)
            if (Native.HidP_GetData(0, list, ref count, d, r, (uint)report.Length) != Native.HidSuccess) return null;
        for (int i = 0; i < count; i++)
        {
            int index = (ushort)data[i];
            uint raw = (uint)(data[i] >> 32);
            if (index >= result.Length) continue;
            if (layout.Buttons.Contains(index)) result[index] = 1; // seuls les boutons enfoncés sont listés
            else if (layout.Axes.TryGetValue(index, out var a))
            {
                float v = !a.Signed ? raw : a.Bits is > 0 and < 32 ? (int)(raw << (32 - a.Bits)) >> (32 - a.Bits) : (int)raw;
                result[index] = (v - a.Min) / a.Range;
            }
        }
        return result;
    }

    /// <summary>
    /// En Bluetooth, les jeux font passer les manettes PlayStation et Switch dans un mode que leur description ne détaille pas.
    /// Positions tirées des pilotes Linux hid-playstation et hid-nintendo.
    /// </summary>
    public static float[]? DecodeSpecial(int vendor, ReadOnlySpan<byte> r)
    {
        if (r.Length < 12) return null;
        return (vendor, r[0]) switch
        {
            (Sony, 0x11) => Values([r[3], r[4], r[5], r[6], r[10], r[11]], [r[7], r[8], (byte)(r[9] & 3)]), // DualShock 4 ; le reste de r[9] est un compteur
            (Sony, 0x31) => Values([r[2], r[3], r[4], r[5], r[6], r[7]], [r[9], r[10], r[11]]),             // DualSense ; r[8] est un compteur
            // Switch Pro : deux axes de 12 bits sur 3 octets, réduits à leurs 8 bits de poids fort
            (Nintendo, 0x30) => Values([Low(r[6], r[7]), r[8], Low(r[9], r[10]), r[11]], [r[3], r[4], r[5]]),
            _ => null
        };
        static byte Low(byte a, byte b) => (byte)((a | (b & 15) << 8) >> 4);
    }

    static float[] Values(ReadOnlySpan<byte> axes, ReadOnlySpan<byte> buttons)
    {
        var v = new float[axes.Length + buttons.Length * 8];
        for (int i = 0; i < axes.Length; i++) v[i] = axes[i] / 255f;
        for (int i = 0; i < buttons.Length * 8; i++) v[axes.Length + i] = buttons[i / 8] >> (i % 8) & 1;
        return v;
    }
}
