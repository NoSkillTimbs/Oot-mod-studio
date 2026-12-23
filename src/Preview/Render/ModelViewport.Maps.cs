using System.ComponentModel;
using System.Diagnostics;
using OpenTK.Graphics.OpenGL4;

namespace OotModStudio.Preview.Render;

/// The eyeballs and maps of the shown model (PreviewPictures): made when first drawn with, kept with its other textures.
public partial class ModelViewport
{
    PreviewMaps _maps = PreviewMaps.None;
    /// What it shows of the textures. The colours alone unless asked: a small or one-time picture needs no maps.
    [DefaultValue(PreviewMaps.None)] public PreviewMaps Maps { get => _maps; set { if (_maps == value) return; _maps = value; Invalidate(); } }

    /// The maps are read while the model already shows, and are drawn as they come. Off for a picture made in one go.
    [DefaultValue(false)] public bool MapsFollow { get; set; }
    /// Maps still being read (tests).
    [Browsable(false)] public bool MapsComing => _coming.Count > 0;

    /// A made picture's key in the texture cache -> the textures it was made from.
    readonly Dictionary<string, string[]> _madeFrom = new(StringComparer.Ordinal);
    readonly Dictionary<string, Task<DecodedTexture?>> _coming = new(StringComparer.Ordinal);
    static readonly SemaphoreSlim Readers = new(2);   // each decoder is parallel inside already
    int _mapsTurn;

    /// What is being read is for a model or textures no longer shown.
    void ForgetComing() { Interlocked.Increment(ref _mapsTurn); _coming.Clear(); }

    /// The material's eyeball as one picture, or 0 (not an eyeball, or a part of it is missing).
    int EyeTexture(PreviewMaterial mat, string? iris)
    {
        if (PreviewPictures.Eyeball(mat) is not { } eye || _textures is not { } from) return 0;
        if (iris != null) eye.Iris = iris;
        return Made($"eye|{eye}|{mat.EyeLook}", [eye.Iris, eye.White, eye.Mask], () => PreviewPictures.Eye(eye, mat.EyeLook, from), false, null);
    }

    /// The material's maps on the GPU, and which it has (bits: 1 normal, 2 occlusion, 4 roughness, 8 metal).
    (int Normal, int Surface, int Has) MapTextures(PreviewMaterial mat)
    {
        if (_textures is not { } from) return default;
        int normal = 0, surface = 0, has = 0;
        mat = MaterialMaps.WithThePicture(mat);
        string? Map(string kind) => MaterialMaps.Sampler(mat, kind) is { } s ? MapOverride?.Invoke(mat.Name, s) ?? mat.Textures[s] : null;
        if (_maps is PreviewMaps.All or PreviewMaps.Normal && Map("n") is { } n)
            normal = Made("normal|" + n, [n], () => PreviewPictures.Normal(n, from), MapsFollow, PixelInternalFormat.Rg8);
        if (_maps != PreviewMaps.Normal)
        {
            string? ao = Map("ao"), rough = Map("rgh"), metal = Map("mt");
            if (ao != null || rough != null || metal != null)
                surface = Made($"surface|{ao}|{rough}|{metal}", [.. new[] { ao, rough, metal }.OfType<string>()], () => PreviewPictures.Surface(ao, rough, metal, from), MapsFollow, PixelInternalFormat.Rgb8);
            if (surface != 0) has = (ao != null ? 2 : 0) | (rough != null ? 4 : 0) | (metal != null ? 8 : 0);
        }
        return (normal, surface, has | (normal != 0 ? 1 : 0));
    }

    /// A made picture on the GPU; 0 while it is still being read, and when it can't be had.
    int Made(string key, string[] sources, Func<DecodedTexture?> make, bool follow, PixelInternalFormat? format)
    {
        if (_texCache.TryGetValue(key, out int t)) return t;
        DecodedTexture? d = null;
        if (!follow)
            try { d = make(); } catch (Exception ex) { Debug.WriteLine($"{key}: {ex.Message}"); }
        else
        {
            if (!_coming.TryGetValue(key, out var task))
            {
                int turn = _mapsTurn;
                _coming[key] = Task.Run(async () =>
                {
                    await Readers.WaitAsync();
                    try { return turn == Volatile.Read(ref _mapsTurn) ? make() : null; }
                    catch (Exception ex) { Debug.WriteLine($"{key}: {ex.Message}"); return null; }
                    finally
                    {
                        Readers.Release();
                        try { if (IsHandleCreated && !IsDisposed) BeginInvoke(Invalidate); } catch (InvalidOperationException) { }
                    }
                });
                return 0;
            }
            if (!task.IsCompleted) return 0;
            _coming.Remove(key);
            d = task.Result;
        }
        _madeFrom[key] = sources;
        return _texCache[key] = d == null ? 0 : Upload(d, format ?? (d.Srgb ? PixelInternalFormat.Srgb8Alpha8 : PixelInternalFormat.Rgba8));
    }
}
