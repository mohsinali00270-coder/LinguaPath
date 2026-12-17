using LinguaPath.Mobile.Core.Services;
using LinguaPath.Shared.Contracts.Tutor;

namespace LinguaPath.Mobile.Controls;

/// <summary>
/// The AI tutor's face, drawn with Microsoft.Maui.Graphics from the look the learner chose (face, skin, hair, eyes, clothes, accessories).
/// The mouth moves while the tutor speaks, the eyes blink, and the expression follows the reply's mood.
/// </summary>
public sealed class TutorAvatarView : GraphicsView
{
    public static readonly BindableProperty LookProperty = BindableProperty.Create(nameof(Look), typeof(TutorLook), typeof(TutorAvatarView),
        TutorLook.From(TutorLooks.Default()), propertyChanged: (b, _, _) => ((TutorAvatarView)b).Redraw());

    public static readonly BindableProperty MoodProperty = BindableProperty.Create(nameof(Mood), typeof(TutorMood), typeof(TutorAvatarView),
        TutorMood.Happy, propertyChanged: (b, _, _) => ((TutorAvatarView)b).Redraw());

    public static readonly BindableProperty IsSpeakingProperty = BindableProperty.Create(nameof(IsSpeaking), typeof(bool), typeof(TutorAvatarView),
        false, propertyChanged: (b, _, _) => ((TutorAvatarView)b).Redraw());

    public static readonly BindableProperty IsListeningProperty = BindableProperty.Create(nameof(IsListening), typeof(bool), typeof(TutorAvatarView),
        false, propertyChanged: (b, _, _) => ((TutorAvatarView)b).Redraw());

    public static readonly BindableProperty IsThinkingProperty = BindableProperty.Create(nameof(IsThinking), typeof(bool), typeof(TutorAvatarView),
        false, propertyChanged: (b, _, _) => ((TutorAvatarView)b).Redraw());

    public static readonly BindableProperty AnimatedProperty = BindableProperty.Create(nameof(Animated), typeof(bool), typeof(TutorAvatarView), true);

    private readonly TutorAvatarDrawable _drawable = new();
    private IDispatcherTimer? _timer;
    private DateTime _nextBlink = DateTime.UtcNow.AddSeconds(3);
    private DateTime _blinkEnds;
    private double _phase;

    public TutorAvatarView()
    {
        Drawable = _drawable;
        BackgroundColor = Colors.Transparent;
        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Stop();
        SemanticProperties.SetDescription(this, "Tutor");
    }

    public TutorLook Look { get => (TutorLook)GetValue(LookProperty); set => SetValue(LookProperty, value); }
    public TutorMood Mood { get => (TutorMood)GetValue(MoodProperty); set => SetValue(MoodProperty, value); }
    public bool IsSpeaking { get => (bool)GetValue(IsSpeakingProperty); set => SetValue(IsSpeakingProperty, value); }
    public bool IsListening { get => (bool)GetValue(IsListeningProperty); set => SetValue(IsListeningProperty, value); }
    public bool IsThinking { get => (bool)GetValue(IsThinkingProperty); set => SetValue(IsThinkingProperty, value); }
    /// <summary>False for small static previews (no blinking timer).</summary>
    public bool Animated { get => (bool)GetValue(AnimatedProperty); set => SetValue(AnimatedProperty, value); }

    private void Start()
    {
        if (!Animated || _timer is not null) return;
        _timer = Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(90);
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    private void Stop()
    {
        _timer?.Stop();
        _timer = null;
    }

    private void Tick()
    {
        var now = DateTime.UtcNow;
        var changed = false;
        if (now >= _nextBlink)
        {
            _blinkEnds = now.AddMilliseconds(140);
            _nextBlink = now.AddMilliseconds(2500 + Random.Shared.Next(3000));
            changed = true;
        }
        var blinking = now < _blinkEnds;
        if (blinking != _drawable.State.Blinking) changed = true;

        var mouth = 0.0;
        if (IsSpeaking)
        {
            // A talking rhythm: two overlapping waves plus a little noise, so it doesn't look mechanical.
            _phase += 0.9;
            mouth = Math.Clamp(0.45 + 0.35 * Math.Sin(_phase) + 0.2 * Math.Sin(_phase * 2.3) + (Random.Shared.NextDouble() - 0.5) * 0.25, 0, 1);
            changed = true;
        }
        else if (_drawable.State.MouthOpen > 0) changed = true;

        if (!changed) return;
        _drawable.State = new TutorFaceState(Mood, IsSpeaking, mouth, blinking, IsListening);
        Invalidate();
    }

    private void Redraw()
    {
        _drawable.Look = Look;
        _drawable.Thinking = IsThinking;
        _drawable.State = _drawable.State with { Mood = Mood, Speaking = IsSpeaking, Listening = IsListening, MouthOpen = IsSpeaking ? _drawable.State.MouthOpen : 0 };
        Invalidate();
    }
}

/// <summary>Draws the avatar in a 100×100 box scaled to the view.</summary>
internal sealed class TutorAvatarDrawable : IDrawable
{
    public TutorLook Look { get; set; } = TutorLook.From(TutorLooks.Default());
    public TutorFaceState State { get; set; } = new(TutorMood.Happy, false, 0, false, false);
    public bool Thinking { get; set; }

    private static Color C(string hex) => Color.FromArgb(hex);

    public void Draw(ICanvas canvas, RectF rect)
    {
        var size = Math.Min(rect.Width, rect.Height);
        if (size <= 1) return;
        canvas.SaveState();
        canvas.Translate(rect.X + (rect.Width - size) / 2, rect.Y + (rect.Height - size) / 2);
        canvas.Scale(size / 100f, size / 100f);
        canvas.Antialias = true;

        var l = Look;
        var skin = C(l.Skin);
        var skinShade = C(l.SkinShade);
        var hair = C(l.Hair);

        // Background disc, with a ring that glows while listening.
        canvas.FillColor = C(l.Background);
        canvas.FillCircle(50, 50, 50);
        if (State.Listening)
        {
            canvas.StrokeColor = Color.FromArgb("#2ECC71");
            canvas.StrokeSize = 3;
            canvas.DrawCircle(50, 50, 48);
        }

        // Clip everything to the disc so shoulders end at its edge.
        var clip = new PathF();
        clip.AppendCircle(50, 50, 50);
        canvas.ClipPath(clip);

        DrawBackHair(canvas, l, hair);
        DrawBody(canvas, l, skin, skinShade);
        DrawHead(canvas, l, skin, skinShade);
        DrawFace(canvas, l, hair, skinShade);
        DrawFrontHair(canvas, l, hair);
        DrawAccessory(canvas, l);
        if (Thinking) DrawThinkingDots(canvas, l);
        if (State.Mood == TutorMood.Proud) DrawSparkle(canvas, 80, 22);

        canvas.RestoreState();
    }

    // ------------------------------------------------------------------ hair behind the head

    private static void DrawBackHair(ICanvas canvas, TutorLook l, Color hair)
    {
        canvas.FillColor = hair;
        switch (l.HairStyle)
        {
            case "long":
                canvas.FillRoundedRectangle(24, 26, 52, 56, 18);
                break;
            case "bob":
                canvas.FillRoundedRectangle(25, 24, 50, 36, 16);
                break;
            case "curly":
                foreach (var (x, y) in new[] { (27f, 40f), (73f, 40f), (25f, 52f), (75f, 52f), (29f, 62f), (71f, 62f) }) canvas.FillCircle(x, y, 8);
                break;
            case "afro":
                canvas.FillCircle(50, 36, 30);
                break;
            case "ponytail":
                canvas.FillEllipse(66, 30, 16, 34);
                break;
            case "hijab":
                // Fabric that frames the face and falls over the shoulders.
                canvas.FillRoundedRectangle(22, 16, 56, 72, 26);
                break;
        }
    }

    // ------------------------------------------------------------------ neck, shoulders and clothes

    private static void DrawBody(ICanvas canvas, TutorLook l, Color skin, Color skinShade)
    {
        var cloth = C(l.OutfitColor);
        var shade = C(l.OutfitShade);

        if (l.HairStyle != "hijab")
        {
            canvas.FillColor = skinShade;
            canvas.FillRectangle(43, 62, 14, 16);
        }

        // Shoulders: a wide rounded shape from below the neck to the bottom edge.
        var body = new PathF();
        body.MoveTo(12, 100);
        body.CurveTo(12, 82, 28, 74, 40, 72);
        body.LineTo(60, 72);
        body.CurveTo(72, 74, 88, 82, 88, 100);
        body.Close();
        canvas.FillColor = cloth;
        canvas.FillPath(body);

        switch (l.Outfit)
        {
            case "shirt":
                Collar(canvas, Colors.White);
                break;
            case "suit":
            case "blazer":
                // Shirt, lapels and (for the suit) a tie.
                canvas.FillColor = Colors.White;
                var shirt = new PathF();
                shirt.MoveTo(42, 72); shirt.LineTo(58, 72); shirt.LineTo(50, 92); shirt.Close();
                canvas.FillPath(shirt);
                canvas.FillColor = shade;
                var left = new PathF();
                left.MoveTo(40, 72); left.LineTo(46, 72); left.LineTo(50, 92); left.LineTo(36, 80); left.Close();
                var right = new PathF();
                right.MoveTo(60, 72); right.LineTo(54, 72); right.LineTo(50, 92); right.LineTo(64, 80); right.Close();
                canvas.FillPath(left);
                canvas.FillPath(right);
                if (l.Outfit == "suit")
                {
                    canvas.FillColor = Color.FromArgb("#B03A2E");
                    var tie = new PathF();
                    tie.MoveTo(48.5f, 73); tie.LineTo(51.5f, 73); tie.LineTo(53, 86); tie.LineTo(50, 90); tie.LineTo(47, 86); tie.Close();
                    canvas.FillPath(tie);
                }
                break;
            case "hoodie":
                canvas.StrokeColor = shade;
                canvas.StrokeSize = 5;
                canvas.DrawArc(36, 62, 28, 18, 200, 340, false, false);
                canvas.StrokeColor = Colors.White;
                canvas.StrokeSize = 1.2f;
                canvas.DrawLine(46, 76, 45, 88);
                canvas.DrawLine(54, 76, 55, 88);
                break;
            case "sweater":
                canvas.StrokeColor = shade;
                canvas.StrokeSize = 3;
                canvas.DrawArc(41, 66, 18, 12, 180, 360, false, false);
                break;
            case "dress":
                canvas.FillColor = skin;
                canvas.FillEllipse(42, 68, 16, 10);
                canvas.FillColor = shade;
                canvas.FillRectangle(36, 73, 3, 10);
                canvas.FillRectangle(61, 73, 3, 10);
                break;
            case "traditional":
                // Embroidered neckline.
                canvas.StrokeColor = Color.FromArgb("#C9A227");
                canvas.StrokeSize = 2;
                canvas.DrawLine(50, 72, 50, 90);
                canvas.FillColor = Color.FromArgb("#C9A227");
                for (var y = 75; y <= 89; y += 4) canvas.FillCircle(53, y, 0.9f);
                canvas.DrawArc(40, 66, 20, 12, 180, 360, false, false);
                break;
            default: // t-shirt
                canvas.StrokeColor = shade;
                canvas.StrokeSize = 2;
                canvas.DrawArc(42, 67, 16, 10, 180, 360, false, false);
                break;
        }
    }

    private static void Collar(ICanvas canvas, Color color)
    {
        canvas.FillColor = color;
        var left = new PathF();
        left.MoveTo(42, 71); left.LineTo(50, 76); left.LineTo(44, 81); left.Close();
        var right = new PathF();
        right.MoveTo(58, 71); right.LineTo(50, 76); right.LineTo(56, 81); right.Close();
        canvas.FillPath(left);
        canvas.FillPath(right);
    }

    // ------------------------------------------------------------------ head

    private static void DrawHead(ICanvas canvas, TutorLook l, Color skin, Color skinShade)
    {
        if (l.HairStyle != "hijab")
        {
            canvas.FillColor = skinShade;
            canvas.FillEllipse(26, 40, 8, 12);
            canvas.FillEllipse(66, 40, 8, 12);
        }
        canvas.FillColor = skin;
        switch (l.FaceShape)
        {
            case "round":
                canvas.FillEllipse(28, 20, 44, 46);
                break;
            case "square":
                canvas.FillRoundedRectangle(29, 20, 42, 46, 12);
                break;
            case "heart":
                var heart = new PathF();
                heart.MoveTo(29, 36);
                heart.CurveTo(29, 18, 71, 18, 71, 36);
                heart.CurveTo(71, 52, 58, 64, 50, 67);
                heart.CurveTo(42, 64, 29, 52, 29, 36);
                heart.Close();
                canvas.FillPath(heart);
                break;
            default: // oval
                canvas.FillEllipse(30, 18, 40, 49);
                break;
        }
    }

    // ------------------------------------------------------------------ eyes, brows, nose, mouth

    private void DrawFace(ICanvas canvas, TutorLook l, Color hair, Color skinShade)
    {
        var mood = State.Mood;
        var thinking = Thinking || mood == TutorMood.Thinking;
        var surprised = mood == TutorMood.Surprised || State.Listening;
        var lookX = thinking ? 1.2f : 0f;
        var lookY = thinking ? -1.2f : 0f;

        // Eyes.
        foreach (var x in new[] { 41f, 59f })
        {
            if (State.Blinking)
            {
                canvas.StrokeColor = Color.FromArgb("#3A2A20");
                canvas.StrokeSize = 1.4f;
                canvas.DrawLine(x - 3.5f, 42, x + 3.5f, 42);
                continue;
            }
            var h = surprised ? 7.5f : 6f;
            canvas.FillColor = Colors.White;
            canvas.FillEllipse(x - 4, 42 - h / 2, 8, h);
            canvas.FillColor = C(l.Eyes);
            canvas.FillCircle(x + lookX, 42 + lookY, 2.4f);
            canvas.FillColor = Color.FromArgb("#111111");
            canvas.FillCircle(x + lookX, 42 + lookY, 1.2f);
            canvas.FillColor = Colors.White;
            canvas.FillCircle(x + lookX + 0.8f, 41.2f + lookY, 0.5f);
            if (mood is TutorMood.Happy or TutorMood.Proud)
            {
                // Smiling eyes: a cheek line under each eye.
                canvas.StrokeColor = skinShade;
                canvas.StrokeSize = 0.8f;
                canvas.DrawArc(x - 4, 44, 8, 3, 200, 340, false, false);
            }
        }

        // Brows.
        canvas.StrokeColor = l.HairStyle is "bald" or "buzz" or "hijab" ? Color.FromArgb("#3A2A20") : hair;
        canvas.StrokeSize = l.Gender == TutorGender.Male ? 2.2f : 1.5f;
        canvas.StrokeLineCap = LineCap.Round;
        var lift = surprised ? -2.5f : 0f;
        canvas.DrawLine(37, 36 + lift, 45, 35 + lift + (thinking ? -1.5f : 0));
        canvas.DrawLine(55, 35 + lift, 63, 36 + lift);

        // Nose.
        canvas.StrokeColor = skinShade;
        canvas.StrokeSize = 1.2f;
        canvas.DrawArc(47.5f, 46, 5, 5, 200, 340, false, false);

        // Blush when happy.
        if (mood is TutorMood.Happy or TutorMood.Proud or TutorMood.Encouraging)
        {
            canvas.FillColor = Color.FromRgba(232, 110, 110, 60);
            canvas.FillEllipse(33, 48, 7, 4);
            canvas.FillEllipse(60, 48, 7, 4);
        }

        // Mouth.
        if (State.Speaking)
        {
            var open = (float)(1.5 + State.MouthOpen * 5);
            canvas.FillColor = Color.FromArgb("#7A2E2E");
            canvas.FillEllipse(45, 55.5f - open / 4, 10, open);
            if (open > 3.5f)
            {
                canvas.FillColor = Colors.White;
                canvas.FillRectangle(46.5f, 55.5f - open / 4, 7, 1.2f);
            }
            return;
        }
        canvas.StrokeColor = Color.FromArgb("#7A2E2E");
        canvas.StrokeSize = 1.6f;
        switch (mood)
        {
            case TutorMood.Surprised:
                canvas.FillColor = Color.FromArgb("#7A2E2E");
                canvas.FillEllipse(48, 54, 4, 5);
                break;
            case TutorMood.Thinking:
                canvas.DrawLine(46, 57, 54, 56);
                break;
            case TutorMood.Proud:
                canvas.FillColor = Color.FromArgb("#7A2E2E");
                var grin = new PathF();
                grin.MoveTo(44, 54); grin.CurveTo(46, 61, 54, 61, 56, 54); grin.Close();
                canvas.FillPath(grin);
                canvas.FillColor = Colors.White;
                canvas.FillRectangle(46, 54, 8, 1.4f);
                break;
            default:
                canvas.DrawArc(44, 50, 12, 8, 200, 340, false, false);
                break;
        }
    }

    // ------------------------------------------------------------------ hair in front

    private static void DrawFrontHair(ICanvas canvas, TutorLook l, Color hair)
    {
        canvas.FillColor = hair;
        switch (l.HairStyle)
        {
            case "short":
            case "long":
            case "bob":
            case "ponytail":
                var cap = new PathF();
                cap.MoveTo(28, 38);
                cap.CurveTo(26, 12, 74, 12, 72, 38);
                cap.CurveTo(64, 28, 50, 26, 42, 30);
                cap.CurveTo(36, 32, 32, 34, 28, 38);
                cap.Close();
                canvas.FillPath(cap);
                break;
            case "curly":
                foreach (var (x, y) in new[] { (34f, 26f), (42f, 20f), (50f, 18f), (58f, 20f), (66f, 26f), (30f, 33f), (70f, 33f) }) canvas.FillCircle(x, y, 7);
                break;
            case "bun":
                canvas.FillCircle(50, 13, 8);
                goto case "short";
            case "buzz":
                canvas.FillColor = hair.WithAlpha(0.55f);
                canvas.FillArc(29, 17, 42, 30, 0, 180, true);
                break;
            case "afro":
                foreach (var (x, y) in new[] { (36f, 22f), (50f, 16f), (64f, 22f) }) canvas.FillCircle(x, y, 10);
                break;
            case "mohawk":
                canvas.FillRoundedRectangle(46, 6, 8, 22, 4);
                canvas.FillColor = hair.WithAlpha(0.35f);
                canvas.FillArc(29, 17, 42, 30, 0, 180, true);
                break;
            case "hijab":
                // The band over the forehead.
                var band = new PathF();
                band.MoveTo(27, 40);
                band.CurveTo(27, 12, 73, 12, 73, 40);
                band.CurveTo(66, 26, 34, 26, 27, 40);
                band.Close();
                canvas.FillPath(band);
                break;
        }
    }

    // ------------------------------------------------------------------ accessories

    private static void DrawAccessory(ICanvas canvas, TutorLook l)
    {
        switch (l.Accessory)
        {
            case "glasses":
            case "sunglasses":
                var dark = l.Accessory == "sunglasses";
                canvas.StrokeColor = Color.FromArgb("#222222");
                canvas.StrokeSize = 1.3f;
                if (dark)
                {
                    canvas.FillColor = Color.FromRgba(20, 20, 20, 220);
                    canvas.FillRoundedRectangle(34.5f, 38, 13, 9, 3);
                    canvas.FillRoundedRectangle(52.5f, 38, 13, 9, 3);
                }
                canvas.DrawRoundedRectangle(34.5f, 38, 13, 9, 3);
                canvas.DrawRoundedRectangle(52.5f, 38, 13, 9, 3);
                canvas.DrawLine(47.5f, 41.5f, 52.5f, 41.5f);
                canvas.DrawLine(34.5f, 41, 30, 40);
                canvas.DrawLine(65.5f, 41, 70, 40);
                break;
            case "earrings":
                if (l.HairStyle == "hijab") break;
                canvas.FillColor = Color.FromArgb("#D4AF37");
                canvas.FillCircle(29, 52, 1.8f);
                canvas.FillCircle(71, 52, 1.8f);
                break;
            case "headphones":
                canvas.StrokeColor = Color.FromArgb("#2B2B2B");
                canvas.StrokeSize = 3;
                canvas.DrawArc(25, 12, 50, 50, 10, 170, false, false);
                canvas.FillColor = Color.FromArgb("#2B2B2B");
                canvas.FillRoundedRectangle(22, 36, 8, 14, 3);
                canvas.FillRoundedRectangle(70, 36, 8, 14, 3);
                break;
            case "cap":
                canvas.FillColor = C(l.OutfitShade);
                canvas.FillArc(28, 12, 44, 32, 0, 180, true);
                canvas.FillRoundedRectangle(46, 25, 30, 4, 2);
                break;
        }
    }

    private void DrawThinkingDots(ICanvas canvas, TutorLook l)
    {
        canvas.FillColor = l.DarkBackground ? Colors.White.WithAlpha(0.8f) : Color.FromRgba(0, 0, 0, 90);
        var t = DateTime.UtcNow.Millisecond / 1000f;
        for (var i = 0; i < 3; i++)
            canvas.FillCircle(76 + i * 6, 16 - (Math.Abs(t * 3 - i) < 0.5 ? 2 : 0), 2);
    }

    private static void DrawSparkle(ICanvas canvas, float x, float y)
    {
        canvas.FillColor = Color.FromArgb("#F5C518");
        var star = new PathF();
        star.MoveTo(x, y - 6); star.LineTo(x + 1.5f, y - 1.5f); star.LineTo(x + 6, y); star.LineTo(x + 1.5f, y + 1.5f);
        star.LineTo(x, y + 6); star.LineTo(x - 1.5f, y + 1.5f); star.LineTo(x - 6, y); star.LineTo(x - 1.5f, y - 1.5f);
        star.Close();
        canvas.FillPath(star);
    }
}
