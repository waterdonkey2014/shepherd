namespace Shepherd.Engine.Runtime;

/// <summary>Kit 15 fixes (vita/notes/kit15-fixes.md): the track's start and end lines -- the guard band (Render/K15Guard.cs) and the loading
/// quotes' zoom (Runtime/K15Quote.cs).</summary>
[ProfileOnly]
public static class K15Fixes
{
    public static string Describe() => Render.K15Guard.Describe() + " | " + K15Quote.Describe();
    public static string Summary() => Render.K15Guard.Summary() + " | " + (Render.SceneRenderer.ShapePersp ? $"[k151 shape persp] ON: {Render.SceneRenderer.ShapePerspDraws:N0} shape draw(s) whose depth spans a lot drawn with their w (SHEPHERD_K151_SHAPEPERSP=0 = kit 15)" : "[k151 shape persp] OFF (kit 15: only band-clipped shapes get their w)") + " | " + K15Quote.Summary();
}
