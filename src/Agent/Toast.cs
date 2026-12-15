using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Windows.Forms;
using Ludolog.Core;
using Timer = System.Windows.Forms.Timer;

namespace Ludolog.Agent;

/// <summary>
/// Notification discrète en bas à droite. Elle ne prend jamais le focus (le jeu garde clavier et souris)
/// et reste affichée tant que la souris est dessus.
/// </summary>
sealed class Toast : Form
{
    enum Kind { Start, End, Question, Idle }

    static readonly List<Toast> Visibles = [];
    static readonly Color Back = Color.FromArgb(0x1C, 0x1E, 0x26), Ink = Color.FromArgb(0xEC, 0xED, 0xF2),
        Muted = Color.FromArgb(0x9A, 0x9E, 0xAE), Gold = Color.FromArgb(0xF2, 0xB8, 0x4B), Empty = Color.FromArgb(0x4A, 0x4E, 0x5E),
        Accent = Color.FromArgb(0x2B, 0xA8, 0x9A), Button = Color.FromArgb(0x2E, 0x31, 0x3D);

    readonly Kind _kind;
    readonly string _title;
    readonly Action<int>? _choose;   // étoile 1..5, ou 1 = Oui / 2 = Non
    readonly Action? _dismissed;
    readonly Bitmap? _icon;
    readonly Timer _timer = new() { Interval = 30 };
    readonly float _scale;
    readonly Font _titleFont, _textFont;
    readonly int _selected;
    string _subtitle;
    int _remaining, _hover, _answer;
    bool _closing, _hoverClose;
    bool _waiting; // reste affichée jusqu'au retour du joueur
    bool _background, _returned;

    public static void ShowStart(Game g, nint window) =>
        new Toast(Kind.Start, g.Name, "Jeu lancé", g.ExePath, 2500, window, 0, null, null).Show();

    public static void ShowEnd(Game g, long seconds, nint window, Action<int> rate) =>
        new Toast(Kind.End, g.Name, $"Partie terminée · {Format.Duration(seconds)}", g.ExePath, 15000, window, g.Rating ?? 0, rate, null).Show();

    /// <summary>answer reçoit null si la notification disparaît sans réponse.</summary>
    public static void ShowQuestion(string name, string exePath, nint window, Action<bool?> answer) =>
        new Toast(Kind.Question, name, "Logiciel inconnu, est-ce un jeu ?", exePath, 15000, window, 0, i => answer(i == 1), () => answer(null)).Show();

    /// <summary>
    /// Affichée pendant toute l'inactivité, puis quelques secondes au retour (ShowReturn).
    /// Si le jeu est en arrière-plan, elle ne reste pas devant ce que fait le joueur.
    /// </summary>
    public static Toast ShowIdle(Game g, nint window, bool background, Action count)
    {
        var t = new Toast(Kind.Idle, g.Name, background ? "Jeu en arrière-plan, temps en pause" : "Inactivité détectée, temps en pause",
            g.ExePath, 10_000, window, 0, _ => count(), null) { _waiting = !background, _background = background };
        t.Show();
        return t;
    }

    public void ShowReturn(long seconds)
    {
        _waiting = false;
        _returned = true;
        _timer.Start();
        if (_answer != 0) return;
        _closing = false;
        _remaining = 10_000;
        _subtitle = $"{Format.Duration(seconds)} {(_background ? "en arrière-plan" : "d'inactivité")} non comptées";
        Invalidate();
    }

    Toast(Kind kind, string title, string subtitle, string exePath, int milliseconds, nint window, int selected, Action<int>? choose, Action? dismissed)
    {
        _kind = kind;
        _title = title;
        _subtitle = subtitle;
        _remaining = milliseconds;
        _selected = selected;
        _choose = choose;
        _dismissed = dismissed;

        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Back;
        DoubleBuffered = true;
        Opacity = 0;
        Text = "Ludolog - notification";

        // En fin de partie, la fenêtre du jeu est déjà détruite : Windows renvoie alors une zone vide, ce qui placerait
        // la notification hors des écrans. On prend l'écran de la souris, celui où l'on vient de quitter le jeu.
        var area = window == 0 ? Rectangle.Empty : Screen.FromHandle(window).WorkingArea;
        if (area.IsEmpty) area = Screen.FromPoint(MousePosition).WorkingArea;
        Location = new Point(area.Right - 50, area.Bottom - 50); // d'abord le bon écran, pour lire son DPI
        _ = Handle;
        _scale = DeviceDpi / 96f;
        _titleFont = new Font("Segoe UI Semibold", 14 * _scale, GraphicsUnit.Pixel);
        _textFont = new Font("Segoe UI", 12 * _scale, GraphicsUnit.Pixel);
        Size = new Size(S(kind == Kind.Start ? 270 : 320), S(kind == Kind.Start ? 60 : 104));
        Location = new Point(area.Right - Width - S(16), area.Bottom - Height - S(16) - Visibles.Sum(t => t.Height + S(8)));
        Visibles.Add(this);

        if (File.Exists(exePath) && Native.ExtractIcon(exePath, S(36)) is var h and not 0)
        {
            using (var ico = Icon.FromHandle(h)) _icon = ico.ToBitmap();
            Native.DestroyIcon(h);
        }
        _timer.Tick += (_, _) => Step();
        _timer.Start();
    }

    int S(float v) => (int)Math.Round(v * _scale);

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            const int WS_EX_TOPMOST = 8, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x8000000;
            var p = base.CreateParams;
            p.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return p;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2, border = 0x00382D2A; // coins arrondis et liseré (Windows 11)
        Native.DwmSetWindowAttribute(Handle, 33, ref round, 4);
        Native.DwmSetWindowAttribute(Handle, 34, ref border, 4);
    }

    void Step()
    {
        if (!_closing)
        {
            if (Opacity < 1) { Opacity = Math.Min(1, Opacity + 0.2); return; }
            _timer.Interval = 100;
            if (_waiting) { _timer.Stop(); return; } // rien à animer pendant l'absence
            if (Bounds.Contains(MousePosition) && _answer == 0) return;
            if ((_remaining -= _timer.Interval) <= 0) { _closing = true; _timer.Interval = 30; }
        }
        else if (Opacity > 0.15) Opacity -= 0.15;
        else Close();
    }

    int ChoiceCount => _kind switch { Kind.End => 5, Kind.Question => 2, Kind.Idle => 1, _ => 0 };
    Rectangle ChoiceRect(int i) => _kind == Kind.End
        ? new(S(14 + (i - 1) * 34), S(60), S(34), S(34))
        : new(S(16 + (i - 1) * 148), S(62), S(_kind == Kind.Idle ? 288 : 140), S(30));
    Rectangle CloseRect => new(Width - S(30), S(6), S(24), S(24));

    int ChoiceAt(Point p)
    {
        if (_answer == 0)
            for (int i = 1; i <= ChoiceCount; i++) if (ChoiceRect(i).Contains(p)) return i;
        return 0;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int hover = ChoiceAt(e.Location);
        bool close = CloseRect.Contains(e.Location);
        Cursor = hover > 0 || close ? Cursors.Hand : Cursors.Default;
        if (hover != _hover || close != _hoverClose) { _hover = hover; _hoverClose = close; Invalidate(); }
    }
    protected override void OnMouseLeave(EventArgs e) { _hover = 0; _hoverClose = false; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (CloseRect.Contains(e.Location)) { Close(); return; }
        int i = ChoiceAt(e.Location);
        if (i == 0) return;
        _answer = i;
        _remaining = 1500;
        _hover = 0;
        Cursor = Cursors.Default;
        try
        {
            _choose!(i);
            _subtitle = _kind == Kind.End ? "Note enregistrée, merci !" : _kind == Kind.Idle ? "C'est noté, ce temps est compté." : i == 1 ? "C'est noté, je suis ce jeu." : "C'est noté, je ne demanderai plus.";
        }
        catch (Exception x)
        {
            Log.Error(x);
            _subtitle = "La réponse n'a pas pu être enregistrée.";
        }
        Invalidate();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        if (_answer == 0) _dismissed?.Invoke();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        int left = S(16);
        if (_icon != null) { g.DrawImage(_icon, S(14), S(12), S(36), S(36)); left = S(62); }
        const TextFormatFlags line = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        TextRenderer.DrawText(g, _title, _titleFont, new Rectangle(left, S(10), Width - left - S(34), S(21)), Ink, line);
        TextRenderer.DrawText(g, _subtitle, _textFont, new Rectangle(left, S(32), Width - left - S(12), S(18)), Muted, line);

        using (var pen = new Pen(_hoverClose ? Ink : Muted, 1.3f * _scale))
        {
            var r = CloseRect;
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, d = 4 * _scale;
            g.DrawLine(pen, cx - d, cy - d, cx + d, cy + d);
            g.DrawLine(pen, cx + d, cy - d, cx - d, cy + d);
        }

        if (_kind == Kind.End)
        {
            int lit = _hover > 0 ? _hover : _answer > 0 ? _answer : _selected;
            for (int i = 1; i <= 5; i++)
            {
                var r = ChoiceRect(i);
                using var brush = new SolidBrush(i <= lit ? Gold : Empty);
                g.FillPolygon(brush, Star(r.X + r.Width / 2f, r.Y + r.Height / 2f, (i == _hover ? 13.5f : 12) * _scale));
            }
        }
        else if (_kind is Kind.Question or Kind.Idle)
        {
            for (int i = 1; i <= ChoiceCount; i++)
            {
                if (_answer != 0 && _answer != i) continue;
                var r = ChoiceRect(i);
                using var path = Rounded(r, S(6));
                using var brush = new SolidBrush(i == _hover || i == _answer ? Accent : Button);
                g.FillPath(brush, path);
                string label = _kind == Kind.Idle ? _background ? "Compter ce temps" : _returned ? "Je n'étais pas inactif" : "Je ne suis pas inactif" : i == 1 ? "Oui" : "Non";
                TextRenderer.DrawText(g, label, _textFont, r, Ink,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
        }
    }

    static GraphicsPath Rounded(Rectangle r, int radius)
    {
        int d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    static PointF[] Star(float cx, float cy, float radius)
    {
        var p = new PointF[10];
        for (int i = 0; i < 10; i++)
        {
            double a = -Math.PI / 2 + i * Math.PI / 5, r = i % 2 == 0 ? radius : radius * 0.45;
            p[i] = new PointF(cx + (float)(r * Math.Cos(a)), cy + (float)(r * Math.Sin(a)));
        }
        return p;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Visibles.Remove(this);
            _timer.Dispose();
            _icon?.Dispose();
            _titleFont?.Dispose();
            _textFont?.Dispose();
        }
        base.Dispose(disposing);
    }
}
