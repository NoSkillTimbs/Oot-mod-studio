using OotModStudio.Preview.GameDraw;

namespace OotModStudio.Preview.Render;

/// Viewport helpers for applying or clearing a resolved <see cref="GameDrawScene"/>.
public static class GameDrawSceneExtensions
{
    /// Puts the scene on a viewport whose Model is <see cref="GameDrawScene.Wearer"/>.
    public static void Apply(this GameDrawScene scene, ModelViewport vp)
    {
        vp.HiddenMaterials.Clear();
        vp.HiddenMaterials.UnionWith(scene.Plan.Wearer.HiddenMaterials);
        vp.BoundModels.Clear();
        vp.BoundModels.AddRange(scene.Bound);
        vp.DetailLevel = scene.Plan.DetailLevel;
        vp.HelperRule = scene.Helper;
    }

    /// Takes everything GameDraw put on a viewport off it again (the default picture).
    public static void ClearGameDraw(this ModelViewport vp)
    {
        vp.HiddenMaterials.Clear();
        vp.BoundModels.Clear();
        vp.DetailLevel = 0;
        vp.HelperRule = null;
    }
}
