using OpenTK.Graphics.OpenGL4;

namespace OotModStudio.Preview.Render;

/// GLSL 3.30 sources and a tiny program wrapper.
internal static class GlShaders
{
    // GPU skinning: bone skinning matrices (InverseBind * World, row-vector) live in an RGBA32F texture,
    // 4 texels (= the 4 matrix rows) per bone. Up to 8 influences per vertex.
    public const string MeshVs = """
        #version 330 core
        layout(location=0) in vec3 aPos;
        layout(location=1) in vec3 aNrm;
        layout(location=2) in vec2 aUv;
        layout(location=3) in uvec4 aBone0;
        layout(location=4) in uvec4 aBone1;
        layout(location=5) in vec4 aW0;
        layout(location=6) in vec4 aW1;
        layout(location=7) in float aHighlight;   // generic value 0 unless a mesh has a highlight buffer
        layout(location=8) in vec4 aCol;          // vertex colour _c0 (white when the file has none)
        uniform sampler2D uBones;
        uniform int uBoneCount;
        uniform mat4 uModel;     // attachment/world transform (row-vector matrix uploaded untransposed)
        uniform mat4 uViewProj;
        out vec3 vNrm;
        out vec2 vUv;
        out vec3 vWorld;
        out float vHighlight;
        out vec4 vCol;
        mat4 boneRows(uint b) {
            int i = int(min(b, uint(max(uBoneCount - 1, 0)))) * 4;
            return mat4(texelFetch(uBones, ivec2(i, 0), 0), texelFetch(uBones, ivec2(i + 1, 0), 0),
                        texelFetch(uBones, ivec2(i + 2, 0), 0), texelFetch(uBones, ivec2(i + 3, 0), 0));
        }
        void main() {
            vec4 p = vec4(0.0); vec3 n = vec3(0.0); float ws = 0.0;
            for (int k = 0; k < 8; k++) {
                float w = k < 4 ? aW0[k] : aW1[k - 4];
                if (w <= 0.0) continue;
                uint b = k < 4 ? aBone0[k] : aBone1[k - 4];
                // GLSL columns = rows of the row-vector matrix M, so r == transpose(M) and r * v == v * M.
                mat4 r = boneRows(b);
                p += w * (r * vec4(aPos, 1.0));
                n += w * (r * vec4(aNrm, 0.0)).xyz;
                ws += w;
            }
            if (ws <= 0.0) { p = vec4(aPos, 1.0); n = aNrm; }
            vec4 wp = uModel * vec4(p.xyz, 1.0);
            vWorld = wp.xyz;
            vNrm = mat3(uModel) * n;
            vUv = aUv;
            vHighlight = aHighlight;
            vCol = aCol;
            gl_Position = uViewProj * wp;
        }
        """;

    public const string MeshFs = """
        #version 330 core
        in vec3 vNrm;
        in vec2 vUv;
        in vec3 vWorld;
        in float vHighlight;
        in vec4 vCol;
        uniform sampler2D uAlbedo;
        uniform int uVertexColour;   // 1: multiply the base colour by the vertex colour (stored as sRGB bytes)
        uniform int uLegacyCurve;    // tests: 1 = the old pow(1/2.2) output curve, for measuring the change
        uniform int uUseTex;
        uniform float uAlphaRef;  // discard below this (0 = opaque material, never discard)
        uniform vec3 uTint;      // linear
        uniform vec3 uEye;
        uniform vec3 uLightDir;  // direction the light travels FROM (normalized, world)
        uniform int uLit;
        uniform vec4 uFlat;      // a > 0 -> output this color (wire overlay)
        uniform int uEyeLayer;   // 0 normal; 1 eye shadow (dark overlay, alpha = mask red * strength); 2 clear cornea (EyeLayers)
        uniform int uMaskSrgb;   // 1: the mask texture is sRGB-decoded by GL; re-encode to read the stored value
        uniform vec3 uShadowColour;     // linear
        uniform float uShadowStrength;
        out vec4 oColor;
        vec3 toDisplay(vec3 c) {
            c = clamp(c, 0.0, 1.0);
            if (uLegacyCurve != 0) return pow(c, vec3(1.0 / 2.2));
            return mix(c * 12.92, 1.055 * pow(c, vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), c));
        }
        void main() {
            if (uFlat.a > 0.0) { oColor = uFlat; return; }
            if (uEyeLayer == 1) {
                float m = texture(uAlbedo, vUv).r;
                if (uMaskSrgb != 0) m = toDisplay(vec3(m)).r;
                float a = m * uShadowStrength;
                if (a < 0.004) discard;
                oColor = vec4(toDisplay(uShadowColour), a);
                return;
            }
            if (uEyeLayer == 2) {
                vec3 N = normalize(vNrm);
                vec3 V = normalize(uEye - vWorld);
                if (dot(N, V) < 0.0) N = -N;
                float ndv = max(dot(N, V), 0.0);
                float F = 0.0255 + 0.9745 * pow(1.0 - ndv, 5.0);   // Schlick, IOR 1.38 (VideoMocap's cornea)
                vec3 H = normalize(uLightDir + V);
                float spec = pow(max(dot(N, H), 0.0), 160.0);
                float a = clamp(F * 0.5 + spec * 0.7, 0.0, 0.8);
                if (a < 0.004) discard;
                oColor = vec4(toDisplay(mix(vec3(0.70, 0.75, 0.82), vec3(1.0), clamp(spec * 1.5, 0.0, 1.0))), a);
                return;
            }
            vec4 base = vec4(uTint, 1.0);
            if (uUseTex != 0) {
                base = texture(uAlbedo, vUv);
                if (base.a < uAlphaRef) discard;
            }
            if (uVertexColour != 0) {
                vec3 vc = clamp(vCol.rgb, 0.0, 1.0);
                base.rgb *= mix(vc / 12.92, pow((vc + 0.055) / 1.055, vec3(2.4)), step(vec3(0.04045), vc));
            }
            vec3 N = normalize(vNrm);
            vec3 V = normalize(uEye - vWorld);
            if (dot(N, V) < 0.0) N = -N;           // two-sided lighting (culling is off)
            vec3 c = base.rgb;
            if (uLit != 0) {
                float hemi = 0.5 + 0.5 * N.y;
                vec3 amb = mix(vec3(0.20, 0.19, 0.18), vec3(0.42, 0.45, 0.52), hemi);
                float d = max(dot(N, uLightDir), 0.0);
                vec3 H = normalize(uLightDir + V);
                float s = pow(max(dot(N, H), 0.0), 32.0) * 0.12;
                float rim = pow(1.0 - max(dot(N, V), 0.0), 3.0) * 0.10;
                c = base.rgb * (amb + vec3(1.0, 0.97, 0.92) * d * 0.85) + vec3(s + rim);
            }
            if (vHighlight > 0.0) c = mix(c, vec3(0.95, 0.04, 0.03) * (0.55 + 0.45 * max(dot(N, uLightDir), 0.0)), clamp(vHighlight, 0.0, 1.0) * 0.8);
            // linear -> display with the sRGB curve (the default framebuffer is not sRGB); the old curve was pow(1/2.2),
            // which lifted the shadows (PREV-GAMMA)
            c = clamp(c, 0.0, 1.0);
            if (uLegacyCurve != 0) c = pow(c, vec3(1.0 / 2.2));
            else c = mix(c * 12.92, 1.055 * pow(c, vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), c));
            oColor = vec4(c, 1.0);
        }
        """;

    public const string LineVs = """
        #version 330 core
        layout(location=0) in vec3 aPos;
        layout(location=1) in vec4 aCol;
        uniform mat4 uViewProj;
        uniform float uPointSize;
        out vec4 vCol;
        void main() { vCol = aCol; gl_Position = uViewProj * vec4(aPos, 1.0); gl_PointSize = uPointSize; }
        """;

    public const string LineFs = """
        #version 330 core
        in vec4 vCol;
        uniform int uRound;
        out vec4 oColor;
        void main() {
            if (uRound != 0) { vec2 d = gl_PointCoord - 0.5; if (dot(d, d) > 0.25) discard; }
            oColor = vCol;
        }
        """;

    public const string BgVs = """
        #version 330 core
        out float vT;
        void main() {
            vec2 p = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2) * 2.0 - 1.0;
            vT = p.y * 0.5 + 0.5;
            gl_Position = vec4(p, 0.0, 1.0);
        }
        """;

    public const string BgFs = """
        #version 330 core
        in float vT;
        uniform vec3 uTop;
        uniform vec3 uBottom;
        out vec4 oColor;
        void main() { oColor = vec4(mix(uBottom, uTop, clamp(vT, 0.0, 1.0)), 1.0); }
        """;

    // Oval vignette (game-menu frame). Colours are display (sRGB) values.
    public const string VignetteFs = """
        #version 330 core
        in float vT;
        uniform vec2 uSize;
        uniform vec3 uCenter;
        uniform vec3 uEdge;
        uniform vec4 uRim;
        uniform vec3 uOutside;
        uniform float uFeather;
        uniform int uShape;        // 0: the game-menu oval; 1: a liquid-glass rounded rectangle filling the view
        uniform float uRadius;     // corner radius, px (shape 1)
        uniform float uGlass;      // the glass rim's width, px (shape 1)
        out vec4 oColor;

        // signed distance to a rounded box (negative inside), in px
        float sdRound(vec2 p, vec2 hb, float r) {
            vec2 q = abs(p) - hb + vec2(r);
            return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
        }

        void main() {
            if (uShape == 1) {
                vec2 p = gl_FragCoord.xy - uSize * 0.5;
                vec2 hb = uSize * 0.5 - vec2(1.5);
                float r = min(uRadius, min(hb.x, hb.y));
                float sd = sdRound(p, hb, r);
                float aa = max(fwidth(sd), 0.75);
                // inside: the stage, lighter in the middle (the same centre/edge colours as the oval)
                float depth = clamp(-sd / (0.5 * min(uSize.x, uSize.y)), 0.0, 1.0);
                vec3 inside = mix(uEdge, uCenter, pow(depth, 0.55));
                // the glass band: how far into the rim (0 at the outer edge, 1 at its inner edge)
                float t = clamp(-sd / uGlass, 0.0, 1.0);
                // the band's outward direction, from the distance field
                vec2 n = normalize(vec2(dFdx(sd), dFdy(sd)) + 1e-6);
                // light from the top left (GL's y runs up): a specular sheen on the edges that face it
                float lit = clamp(dot(n, normalize(vec2(-0.55, 0.85))), -1.0, 1.0);
                float body = 1.0 - smoothstep(0.0, 1.0, t);                         // the glass thickens toward the edge
                vec3 tint = mix(inside, uRim.rgb, 0.35 * uRim.a);
                vec3 glass = mix(inside, tint + vec3(0.06), body * 0.85);
                glass += vec3(1.0) * pow(max(lit, 0.0), 3.0) * body * 0.32;         // sheen, top and left
                glass -= vec3(0.10) * pow(max(-lit, 0.0), 2.0) * body;              // shade, bottom and right
                // the bright lip on the outer edge and the refraction line where the glass meets the stage
                float lip = 1.0 - smoothstep(0.0, 1.6, -sd);
                glass = mix(glass, vec3(1.0), lip * (0.30 + 0.45 * max(lit, 0.0)));
                float inner = 1.0 - smoothstep(0.0, 1.4, abs(-sd - uGlass));
                glass = mix(glass, inside * 0.55, inner * 0.55);
                glass += vec3(1.0) * (1.0 - smoothstep(0.0, 1.2, abs(-sd - uGlass - 1.5))) * 0.10 * max(-lit, 0.0);
                vec3 c = mix(inside, glass, step(-sd, uGlass + 2.0));
                // outside: the page, with a soft shadow under the glass
                float shadow = (1.0 - smoothstep(0.0, 10.0, sd)) * 0.35;
                vec3 out_ = uOutside * (1.0 - shadow);
                c = mix(c, out_, smoothstep(-aa, aa, sd));
                oColor = vec4(c, 1.0);
                return;
            }
            vec2 uv = gl_FragCoord.xy / uSize;
            float d = length((uv - 0.5) / vec2(0.46));          // 1.0 on an ellipse spanning 92% of width/height
            float px = fwidth(d);
            vec3 inside = mix(uCenter, uEdge, pow(smoothstep(0.0, 1.0, d), 1.6));
            vec3 c = mix(inside, uOutside, smoothstep(1.0 - px, 1.0 + px, d));
            float rim = 1.0 - smoothstep(0.0, uFeather + px, abs(d - 1.0));
            c = mix(c, uRim.rgb, rim * uRim.a);
            oColor = vec4(c, 1.0);
        }
        """;

    // Ground contact shadow: a radial blob on a quad at y = ground.
    public const string ShadowVs = """
        #version 330 core
        uniform mat4 uViewProj;
        uniform vec3 uCenter;
        uniform vec2 uRadius;
        out vec2 vQ;
        void main() {
            vec2 q = vec2((gl_VertexID & 1) * 2 - 1, (gl_VertexID >> 1) * 2 - 1);
            vQ = q;
            gl_Position = uViewProj * vec4(uCenter + vec3(q.x * uRadius.x, 0.0, q.y * uRadius.y), 1.0);
        }
        """;

    public const string ShadowFs = """
        #version 330 core
        in vec2 vQ;
        uniform float uStrength;
        out vec4 oColor;
        void main() {
            float r = length(vQ);
            float a = (1.0 - smoothstep(0.0, 1.0, r)) ;
            a = a * a * uStrength;
            if (a <= 0.001) discard;
            oColor = vec4(0.0, 0.0, 0.0, a);
        }
        """;
}

internal sealed class GlProgram : IDisposable
{
    public int Handle { get; }
    readonly Dictionary<string, int> _loc = new(StringComparer.Ordinal);

    public GlProgram(string vs, string fs)
    {
        int v = Compile(ShaderType.VertexShader, vs), f = Compile(ShaderType.FragmentShader, fs);
        Handle = GL.CreateProgram();
        GL.AttachShader(Handle, v); GL.AttachShader(Handle, f);
        GL.LinkProgram(Handle);
        GL.GetProgram(Handle, GetProgramParameterName.LinkStatus, out int ok);
        GL.DetachShader(Handle, v); GL.DetachShader(Handle, f);
        GL.DeleteShader(v); GL.DeleteShader(f);
        if (ok == 0) throw new InvalidOperationException("GL link failed: " + GL.GetProgramInfoLog(Handle));
    }

    static int Compile(ShaderType t, string src)
    {
        int s = GL.CreateShader(t);
        GL.ShaderSource(s, src);
        GL.CompileShader(s);
        GL.GetShader(s, ShaderParameter.CompileStatus, out int ok);
        if (ok == 0) { var log = GL.GetShaderInfoLog(s); GL.DeleteShader(s); throw new InvalidOperationException($"GL {t} compile failed: {log}"); }
        return s;
    }

    public int this[string name]
    {
        get
        {
            if (!_loc.TryGetValue(name, out int l)) _loc[name] = l = GL.GetUniformLocation(Handle, name);
            return l;
        }
    }

    public void Use() => GL.UseProgram(Handle);

    public unsafe void Mat(string name, System.Numerics.Matrix4x4 m) => GL.UniformMatrix4(this[name], 1, false, (float*)&m);
    public void Vec3(string name, System.Numerics.Vector3 v) => GL.Uniform3(this[name], v.X, v.Y, v.Z);
    public void Vec4(string name, System.Numerics.Vector4 v) => GL.Uniform4(this[name], v.X, v.Y, v.Z, v.W);
    public void Int(string name, int v) => GL.Uniform1(this[name], v);
    public void Float(string name, float v) => GL.Uniform1(this[name], v);

    public void Dispose() => GL.DeleteProgram(Handle);
}
