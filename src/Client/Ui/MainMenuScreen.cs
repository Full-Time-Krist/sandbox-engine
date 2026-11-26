using System.Numerics;
using Engine.Graphics;
using Engine.Ui;
using Silk.NET.Maths;
using Silk.NET.OpenGL;

namespace Client.Ui;

/// <summary>Главное меню живёт в том же окне и не требует загруженного мира.</summary>
internal sealed class MainMenuScreen : IDisposable
{
    private readonly GL _gl;
    private readonly TrueTypeFont _font;
    private readonly SpriteBatch _batch;
    private Texture2D? _texture;
    private UiCanvas _canvas = null!;
    private int _scale;

    public string? Error { get; set; }

    public MainMenuScreen(GL gl, string fontPath, Vector2D<int> screen)
    {
        _gl = gl;
        _font = TrueTypeFont.Load(fontPath);
        _batch = new SpriteBatch(gl);
        Rebuild(UiScale.For(Math.Max(1, screen.X), Math.Max(1, screen.Y)));
    }

    public PixelRect PlayBounds(Vector2D<int> screen) => ButtonBounds(screen, 0);
    public PixelRect ExitBounds(Vector2D<int> screen) => ButtonBounds(screen, 1);

    private static PixelRect ButtonBounds(Vector2D<int> screen, int index)
    {
        var scale = UiScale.For(Math.Max(1, screen.X), Math.Max(1, screen.Y));
        return new PixelRect((screen.X - 180 * scale) / 2, screen.Y / 2 + (index * 36 - 4) * scale,
            180 * scale, 28 * scale);
    }

    public void Draw(Vector2D<int> screen, Vector2 mouse)
    {
        var scale = UiScale.For(screen.X, screen.Y);
        if (scale != _scale)
            Rebuild(scale);

        _canvas.Clear();
        _canvas.FillRect(0, 0, screen.X, screen.Y, new UiColor(20, 34, 46));
        _canvas.FillRect(0, screen.Y * 0.72f, screen.X, screen.Y * 0.28f, new UiColor(27, 49, 42));
        var title = "SANDBOX ENGINE";
        var titleX = (screen.X - _canvas.MeasureText(title)) / 2;
        _canvas.DrawText(title, titleX + scale, screen.Y / 2 - 68 * scale + scale, new UiColor(8, 16, 20));
        _canvas.DrawText(title, titleX, screen.Y / 2 - 68 * scale, new UiColor(245, 232, 180));
        DrawButton(PlayBounds(screen), "Играть в world", mouse);
        DrawButton(ExitBounds(screen), "Выход", mouse);
        if (Error != null)
        {
            var message = Error.Length > 55 ? Error[..55] + "…" : Error;
            _canvas.DrawText(message, (screen.X - _canvas.MeasureText(message)) / 2,
                screen.Y / 2 + 76 * scale, new UiColor(255, 145, 130));
        }
        _batch.Draw(_canvas, screen, _texture!, null);
    }

    private void DrawButton(PixelRect bounds, string label, Vector2 mouse)
    {
        var hover = bounds.Contains(mouse);
        _canvas.FillRect(bounds.X, bounds.Y, bounds.Width, bounds.Height,
            hover ? new UiColor(88, 120, 96) : new UiColor(62, 81, 75));
        _canvas.DrawFrame(bounds.X, bounds.Y, bounds.Width, bounds.Height, _scale,
            hover ? new UiColor(245, 232, 180) : new UiColor(147, 163, 151));
        _canvas.DrawText(label, bounds.X + (bounds.Width - _canvas.MeasureText(label)) / 2,
            bounds.Y + (bounds.Height - 10 * _scale) / 2, UiColor.White);
    }

    private void Rebuild(int scale)
    {
        var atlas = UiAtlas.Build(_font, Hud.CapHeight * scale, UiAtlas.DefaultCharacters);
        _texture?.Dispose();
        _texture = new Texture2D(_gl, atlas.Image);
        _canvas = new UiCanvas(atlas);
        _scale = scale;
    }

    public void Dispose()
    {
        _texture?.Dispose();
        _batch.Dispose();
        _font.Dispose();
    }
}
