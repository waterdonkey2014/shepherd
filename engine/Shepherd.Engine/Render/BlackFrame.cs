using Shepherd.Engine.Native;
using static Shepherd.Engine.Render.Sdl;
namespace Shepherd.Engine.Render;

/// <summary>kit #4 (M1, black-frame GC): is the frame on screen covered? A frame counts as covered when one of its draws is an opaque
/// quad over the whole screen -- four vertices whose bounds contain the screen, every vertex alpha >= 0.99, normal or no blending, and
/// an opaque texture (Texture2D.whiteTexture or a solid colour texture: what an untextured UI Image draws with) -- and what is drawn
/// after it covers at most <see cref="KitMaxOnTop"/> of the screen (the bounding boxes of the later draws, summed). That is what the
/// game's scene transitions show at their black hold (MMTransition's full-screen Images at alpha 1, "fade to black" / "white fade",
/// with the loading icon and its text on top); a screen with an opaque backdrop under real content (the splash logos, a book or
/// comic page over a black panel) is not covered. Only the main thread's draws are looked at: with
/// SHEPHERD_MT_RENDER=1 the screen cameras' draws are built on the render thread, the overlay canvases (where the transition's
/// Images live) still here. Nothing here changes a draw: it reads the vertices SceneRenderer hands the backend.</summary>
public static class BlackFrame
{
    /// <summary>The last completed frame -- the one on screen while the next frame's scripts run -- was covered.</summary>
    public static bool LastCovered { get; private set; }
    /// <summary>The frame number of <see cref="LastCovered"/>'s frame, and a short description of its cover draw (for the log).</summary>
    public static int LastFrame { get; private set; } = -1;
    public static string LastNote => !_lastCover ? "" : $"'{_lastTex?.Name}' rgb {_lastRgbA.X:F2},{_lastRgbA.Y:F2},{_lastRgbA.Z:F2} alpha {_lastRgbA.W:F3}, {_lastTop * 100:F0} % drawn on top" + (_lastBlackOnTop > 0 ? $" + {_lastBlackOnTop} black draw(s) on the black cover not counted (kit 15)" : "");
    // (kit #12 walka: _lastCover / _lastTop are internal -- read by the opt-in intro arm in Icalls/BundleIcalls.cs, SHEPHERD_K12_INTRO=1 -- and no member
    // is added: the AOT cold lists key engine methods by token, so a new method or property shifts every later one; vita/notes/kit12-walka.md)
    static bool _covered; internal static bool _lastCover; static NTexture _tex, _lastTex; static System.Numerics.Vector4 _rgba, _lastRgbA; internal static double _lastTop;
    static int _mainThread = -1; static double _onTop; static int _w, _h;
    /// <summary>The share of the screen the draws after the cover may take (bounding boxes, summed): the loading icon and its text.</summary>
    public const double KitMaxOnTop = 0.15;
    /// <summary>Kit #11 walk (the intro's load peak; vita/notes/kit11-walk.md), OPT-IN (SHEPHERD_K11_COVER=1): the game's MMTransition black hold
    /// before the QuoteScreen and before / after the intro's scene load draws its loading icon and text over 16-18 % of the screen (VLX,
    /// SHEPHERD_BLACK_DEBUG=1 on the walk), so kit #4's 15 % counts those UnloadUnusedAssets calls as visible. With the switch a frame whose
    /// cover has up to 20 % on top counts as covered too -- for the growth gate only (<see cref="LastCoveredWide"/>): measured on the walk,
    /// the scene-load override there (a full collection right after the intro's load, which frees nothing) raised the arena peak by 5 MiB
    /// (evacuation copies at the live peak); the gated pre-load collection alone is measured in the note. Off = kit #10 exactly.</summary>
    public static readonly bool WideCover = Environment.GetEnvironmentVariable("SHEPHERD_K11_COVER") == "1" && Environment.GetEnvironmentVariable("SHEPHERD_K11_WALK") != "0";
    const double WideMaxOnTop = 0.20;
    /// <summary>Kit #11 walk (SHEPHERD_K11_COVER=1): the last completed frame was covered with more than kit #4's 15 % but at most 20 % on top.</summary>
    public static bool LastCoveredWide { get; private set; }
    /// <summary>The last completed frame is ALL BLACK by its own draws: its cover is black (rgb 0) at full alpha (every vertex 1.0) and nothing is
    /// drawn over it (0 % on top; a black draw on the black cover leaves every pixel black, <see cref="BlackOnBlack"/>). A conservative test: a
    /// frame it calls black has no pixel above 0; a black frame drawn any other way is not called black. Read by the boot screen's end
    /// (Runtime/K10Boot.cs).</summary>
    public static bool LastAllBlack { get; private set; }
    static readonly bool Debug = Environment.GetEnvironmentVariable("SHEPHERD_BLACK_DEBUG") == "1";

    /// <summary>Kit #6 gpulight: a cover was seen earlier in this frame (main thread), so every later screen draw adds its bounding box
    /// (<see cref="Draw"/> reads the vertices): a draw whose vertices are made on the GPU is drawn on the CPU instead.</summary>
    internal static bool CoveredSoFar => _covered;
    /// <summary>SceneRenderer.Frame's start (main thread).</summary>
    internal static void BeginFrame() { _covered = false; _tex = null; _onTop = 0; _blackOnTop = 0; _mainThread = Environment.CurrentManagedThreadId; }

    /// <summary>Kit 15 mem ("One cleanup per loading hold", vita/notes/kit15-mem.md): a draw after a BLACK cover whose every vertex is black (rgb 0)
    /// and whose colour is its texture times its vertex colour, blended normally, premultiplied or not at all, writes black over black -- the
    /// pixels stay black whatever the texture holds -- so its box is not counted as drawn on top. Kit 14.3's late-binding sprite atlas fix gave the
    /// game's MMTransition overlays their 'ScreenOverlays' atlas texture: three full-screen quads with black vertices at alpha 1 over the black hold
    /// (kit 14.1 drew them as solid black quads, i.e. as covers themselves), and from then on every loading hold read "300 % drawn on top" and no
    /// covered collection ran on any kit 14.3 / 14.4 start (device, VLX, the MT Mac drives). Reads the draw only; nothing drawn changes (the
    /// render paths read CoveredSoFar, which this does not touch). SHEPHERD_K15_COVERBLACK=0 (or the track master SHEPHERD_K15_MEM=0) = kit 14.4's
    /// count (every later draw's box).</summary>
    public static readonly bool BlackOnBlack = (Environment.GetEnvironmentVariable("SHEPHERD_K15_COVERBLACK") ?? "").Trim() != "0" && (Environment.GetEnvironmentVariable("SHEPHERD_K15_MEM") ?? "").Trim() != "0";
    static int _blackOnTop; internal static int _lastBlackOnTop;
    static bool _coverBlack;
    public static long BlackOnTopTotal;
    static bool IsBlack(float r, float g, float b) => r <= 0.5f / 255 && g <= 0.5f / 255 && b <= 0.5f / 255;
    static bool AllBlack(Vertex[] v, int nv)
    {
        for (int i = 0; i < nv; i++) { var c = v[i].color; if (!IsBlack(c.r, c.g, c.b)) return false; }
        return true;
    }

    /// <summary>One draw of the frame (SceneRenderer.SubmitIdx: every draw to the screen), before or after the backend got it. Cheap for
    /// the common case: nothing covered yet and not a 4-vertex opaque candidate -> return at once; once a cover is seen, every later draw
    /// (any vertex count: TMP text, Spine and other meshes) adds its bounding box to what is drawn on top.</summary>
    internal static void Draw(Vertex[] v, int nv, int ni, NTexture tex, uint blend, int screenW, int screenH) => Draw(v, nv, ni, tex, blend, screenW, screenH, false);
    /// <summary><paramref name="tinted"/>: the draw's colour is its texture times its vertex colour (SceneRenderer.SubmitIdx's plain path: not a distance-field
    /// text, not a lit draw, not an owner-local program) -- see <see cref="BlackOnBlack"/>.</summary>
    internal static void Draw(Vertex[] v, int nv, int ni, NTexture tex, uint blend, int screenW, int screenH, bool tinted)
    {
        if (!_covered && (nv != 4 || v[0].color.a < 0.99f)) return;   // (the common case, cheaply: not a cover candidate, nothing covered yet)
        if (Environment.CurrentManagedThreadId != _mainThread) return;
        if (_covered && nv > 0 && tinted && BlackOnBlack && IsBlack(_rgba.X, _rgba.Y, _rgba.Z) && (blend == BLENDMODE_BLEND || blend == BLENDMODE_NONE || blend == BLENDMODE_BLEND_PREMULTIPLIED) && AllBlack(v, nv))
            _blackOnTop++;   // kit 15 mem: black on the black cover -- leaves every pixel black, so it is not "drawn on top" (BlackOnBlack)
        else if (_covered && nv > 0)
        {   // a draw on top of the cover: its bounding box, clipped to the screen
            float bx0 = v[0].position.x, bx1 = bx0, by0 = v[0].position.y, by1 = by0;
            for (int i = 1; i < nv; i++) { var p = v[i].position; if (p.x < bx0) bx0 = p.x; if (p.x > bx1) bx1 = p.x; if (p.y < by0) by0 = p.y; if (p.y > by1) by1 = p.y; }
            bx0 = Math.Max(bx0, 0); by0 = Math.Max(by0, 0); bx1 = Math.Min(bx1, screenW); by1 = Math.Min(by1, screenH);
            if (bx1 > bx0 && by1 > by0) _onTop += (double)(bx1 - bx0) * (by1 - by0);
        }
        if (nv != 4 || ni < 6) return;
        if (blend != BLENDMODE_BLEND && blend != BLENDMODE_NONE && blend != BLENDMODE_BLEND_PREMULTIPLIED) return;
        float x0 = v[0].position.x, x1 = x0, y0 = v[0].position.y, y1 = y0, amin = v[0].color.a;
        for (int i = 1; i < 4; i++)
        {
            var p = v[i].position; if (p.x < x0) x0 = p.x; if (p.x > x1) x1 = p.x; if (p.y < y0) y0 = p.y; if (p.y > y1) y1 = p.y;
            if (v[i].color.a < amin) amin = v[i].color.a;
        }
        bool full = x0 <= 0.5f && y0 <= 0.5f && x1 >= screenW - 0.5f && y1 >= screenH - 0.5f;
        if (Debug && full) Log.Info($"[blackframe] f{Runtime.Time.FrameCount} full-screen quad: tex '{tex?.Name}' {tex?.Width}x{tex?.Height} solid={IsSolid(tex)} blend {blend} alpha min {amin:F3} rgb {v[0].color.r:F2},{v[0].color.g:F2},{v[0].color.b:F2}");
        if (!full || amin < 0.99f || !IsSolid(tex)) return;
        _covered = true; _onTop = 0; _w = screenW; _h = screenH;   // (a later cover hides what was drawn before it)
        _tex = tex; _rgba = new System.Numerics.Vector4(v[0].color.r, v[0].color.g, v[0].color.b, amin);
        _coverBlack = tinted && AllBlack(v, 4);   // (LastAllBlack: the cover's colour is its texture times its vertex colour, and all four vertices are black)
    }

    /// <summary>An opaque texture: none (a colour-only draw) or one of the engine's solid colour textures (Texture2D.whiteTexture & co.:
    /// what untextured UI draws with) with alpha 255.</summary>
    static bool IsSolid(NTexture t) => t == null || t.Solid && t.SolidAlpha == 255;
    /// <summary>Kit 14.2 world (MtRender's lit capture): a texture a cover can be drawn with (<see cref="Draw"/>'s own test).</summary>
    internal static bool CoverTexture(NTexture t) => IsSolid(t);

    /// <summary>SceneRenderer.Frame's end (main thread): this frame is now the one on screen.</summary>
    internal static void EndFrame()
    {
        double top = _covered && _w > 0 && _h > 0 ? _onTop / ((double)_w * _h) : 0;
        LastCovered = _covered && top <= KitMaxOnTop; LastFrame = Runtime.Time.FrameCount;
        LastCoveredWide = WideCover && _covered && !LastCovered && top <= WideMaxOnTop;
        _lastCover = _covered; _lastTex = _tex; _lastRgbA = _rgba; _lastTop = top;   // (the note is formatted only when asked for: no allocation per frame)
        _lastBlackOnTop = _covered ? _blackOnTop : 0; BlackOnTopTotal += _lastBlackOnTop;
        LastAllBlack = _covered && _coverBlack && _rgba.W >= 1f && top <= 0;
        Runtime.BlackFrameGc.Track();   // M1's growth gate: the heap after each major
        if (Debug && _covered) Log.Info($"[blackframe] f{LastFrame} {(LastCovered ? "covered" : "NOT covered")} by {LastNote}{(LastAllBlack ? " -- ALL BLACK" : "")}");
    }
}
