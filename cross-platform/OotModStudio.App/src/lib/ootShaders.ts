import * as THREE from "three";

/**
 * Stable FNV-1a pastel tint per material name (linear RGB), ported 1:1 from ModelViewport.Tint().
 */
export function materialPastelTint(name: string): THREE.Vector3 {
  let h = 2166136261 >>> 0;
  for (let i = 0; i < name.length; i++) {
    h = Math.imul(h ^ name.charCodeAt(i), 16777619) >>> 0;
  }
  const hue = (h % 360) / 360;
  const r = Math.min(1, Math.max(0, Math.abs(hue * 6 - 3) - 1));
  const g = Math.min(1, Math.max(0, 2 - Math.abs(hue * 6 - 2)));
  const b = Math.min(1, Math.max(0, 2 - Math.abs(hue * 6 - 4)));
  const s = 0.35;
  const v = 0.85;
  const sr = ((r - 1) * s + 1) * v;
  const sg = ((g - 1) * s + 1) * v;
  const sb = ((b - 1) * s + 1) * v;
  const lin = (c: number) => (c <= 0.04045 ? c / 12.92 : Math.pow((c + 0.055) / 1.055, 2.4));
  return new THREE.Vector3(lin(sr), lin(sg), lin(sb));
}

/**
 * Vertex shader supporting both static Mesh and GPU-skinned SkinnedMesh (Three.js AnimationMixer).
 * Supports standard JOINTS_0/WEIGHTS_0 via Three.js skinning chunks and preserves secondary weights when present.
 */
const VERTEX_SHADER = /* glsl */ `
#include <common>
#include <skinning_pars_vertex>

varying vec3 vNormalWorld;
varying vec2 vUv;
varying vec3 vWorldPos;
varying vec4 vColor;

void main() {
  vUv = uv;
  #ifdef USE_COLOR_ALPHA
    vColor = color;
  #elif defined(USE_COLOR)
    vColor = vec4(color, 1.0);
  #else
    vColor = vec4(1.0);
  #endif

  vec3 objectNormal = vec3(normal);
  vec3 transformed = vec3(position);

  #include <skinbase_vertex>
  #include <skinnormal_vertex>
  #include <skinning_vertex>

  vec4 worldPosition = modelMatrix * vec4(transformed, 1.0);
  vWorldPos = worldPosition.xyz;
  vNormalWorld = normalize(mat3(modelMatrix) * objectNormal);
  gl_Position = projectionMatrix * viewMatrix * worldPosition;
}
`;

/**
 * Exact port of src/Preview/Render/GlShaders.cs MeshFs:
 * - Two-sided hemisphere + camera-relative key + Blinn-Phong specular + Fresnel rim
 * - EyeLayer 1 (lid shadow red-channel mask * 0.6 opacity)
 * - EyeLayer 2 (clear cornea Schlick Fresnel IOR 1.38 + specular 160)
 * - Exact IEC sRGB display transfer curve
 */
const FRAGMENT_SHADER = /* glsl */ `
precision highp float;

varying vec3 vNormalWorld;
varying vec2 vUv;
varying vec3 vWorldPos;
varying vec4 vColor;

uniform sampler2D uAlbedo;
uniform int uUseTex;
uniform int uHasTex;
uniform int uVertexColour;
uniform float uAlphaRef;
uniform vec3 uTint;
uniform vec3 uConstantColor;
uniform int uHasConstantColor;
uniform vec3 uLightDir;
uniform int uEyeLayer;
uniform int uMaskSrgb;
uniform vec3 uShadowColour;
uniform float uShadowStrength;

vec3 toDisplay(vec3 c) {
  c = clamp(c, 0.0, 1.0);
  return mix(c * 12.92, 1.055 * pow(c, vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), c));
}

vec3 srgbToLinear(vec3 c) {
  c = clamp(c, 0.0, 1.0);
  return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(vec3(0.04045), c));
}

void main() {
  vec3 N = normalize(vNormalWorld);
  vec3 V = normalize(cameraPosition - vWorldPos);
  if (dot(N, V) < 0.0) N = -N;

  if (uEyeLayer == 1) {
    if (uHasTex == 0 || uUseTex == 0) discard;
    float m = texture2D(uAlbedo, vUv).r;
    if (uMaskSrgb != 0) m = toDisplay(vec3(m)).r;
    float a = m * uShadowStrength;
    if (a < 0.004) discard;
    gl_FragColor = vec4(toDisplay(uShadowColour), a);
    return;
  }

  if (uEyeLayer == 2) {
    float ndv = max(dot(N, V), 0.0);
    float F = 0.0255 + 0.9745 * pow(1.0 - ndv, 5.0);
    vec3 H = normalize(uLightDir + V);
    float spec = pow(max(dot(N, H), 0.0), 160.0);
    float a = clamp(F * 0.5 + spec * 0.7, 0.0, 0.8);
    if (a < 0.004) discard;
    vec3 col = mix(vec3(0.70, 0.75, 0.82), vec3(1.0), clamp(spec * 1.5, 0.0, 1.0));
    gl_FragColor = vec4(toDisplay(col), a);
    return;
  }

  vec4 base = vec4(uHasConstantColor != 0 ? uConstantColor : uTint, 1.0);
  if (uUseTex != 0 && uHasTex != 0) {
    vec4 texel = texture2D(uAlbedo, vUv);
    if (uAlphaRef > 0.0 && texel.a < uAlphaRef) discard;
    base = vec4(srgbToLinear(texel.rgb), texel.a);
  }

  if (uVertexColour != 0) {
    base.rgb *= srgbToLinear(vColor.rgb);
  }

  float hemi = 0.5 + 0.5 * N.y;
  vec3 amb = mix(vec3(0.20, 0.19, 0.18), vec3(0.42, 0.45, 0.52), hemi);
  float d = max(dot(N, uLightDir), 0.0);
  vec3 H = normalize(uLightDir + V);
  float s = pow(max(dot(N, H), 0.0), 32.0) * 0.12;
  float rim = pow(1.0 - max(dot(N, V), 0.0), 3.0) * 0.10;
  vec3 c = base.rgb * (amb + vec3(1.0, 0.97, 0.92) * d * 0.85) + vec3(s + rim);

  gl_FragColor = vec4(toDisplay(c), 1.0);
}
`;

export interface OotMaterialExtras {
  eyeLayer?: "none" | "shadow" | "cornea";
  maskSrgb?: boolean;
  alphaTest?: boolean;
  alphaRef?: number;
  translucent?: boolean;
  vertexColours?: boolean;
  hiddenByGameDraw?: boolean;
}

export function createOotShaderMaterial(opts: {
  name: string;
  albedoMap: THREE.Texture | null;
  constantColor: THREE.Color | null;
  extras: OotMaterialExtras;
  hasVertexColors: boolean;
  useTextures: boolean;
  showVertexColors: boolean;
}): THREE.ShaderMaterial {
  const eyeLayerCode =
    opts.extras.eyeLayer === "shadow" ? 1 : opts.extras.eyeLayer === "cornea" ? 2 : 0;
  const isOverlay = eyeLayerCode !== 0;

  if (opts.albedoMap) {
    opts.albedoMap.colorSpace = THREE.NoColorSpace;
    opts.albedoMap.needsUpdate = true;
  }

  const mat = new THREE.ShaderMaterial({
    name: opts.name,
    vertexShader: VERTEX_SHADER,
    fragmentShader: FRAGMENT_SHADER,
    side: THREE.DoubleSide,
    transparent: isOverlay,
    depthWrite: !isOverlay,
    vertexColors: opts.hasVertexColors,
    uniforms: {
      uAlbedo: { value: opts.albedoMap },
      uUseTex: { value: opts.useTextures ? 1 : 0 },
      uHasTex: { value: opts.albedoMap ? 1 : 0 },
      uVertexColour: {
        value: opts.showVertexColors && opts.hasVertexColors && opts.extras.vertexColours ? 1 : 0,
      },
      uAlphaRef: { value: opts.extras.alphaTest ? (opts.extras.alphaRef ?? 0.5) : 0.0 },
      uTint: { value: materialPastelTint(opts.name) },
      uConstantColor: {
        value: opts.constantColor
          ? new THREE.Vector3(opts.constantColor.r, opts.constantColor.g, opts.constantColor.b)
          : new THREE.Vector3(0.5, 0.5, 0.5),
      },
      uHasConstantColor: { value: !opts.albedoMap && opts.constantColor ? 1 : 0 },
      uLightDir: { value: new THREE.Vector3(-0.35, 0.72, 0.6).normalize() },
      uEyeLayer: { value: eyeLayerCode },
      uMaskSrgb: { value: opts.extras.maskSrgb ? 1 : 0 },
      uShadowColour: { value: new THREE.Vector3(0.02, 0.02, 0.03) },
      uShadowStrength: { value: 0.6 },
    },
  });

  mat.userData = {
    ootExtras: opts.extras,
    hasVertexColors: opts.hasVertexColors,
    eyeLayerCode,
  };

  return mat;
}

/**
 * Ground contact shadow quad matching GlShaders.ShadowVs / ShadowFs.
 */
export function createContactShadowMesh(box: THREE.Box3): THREE.Mesh {
  const size = new THREE.Vector3();
  const center = new THREE.Vector3();
  box.getSize(size);
  box.getCenter(center);

  const rx = Math.max(
    Math.max(size.x, size.z * 0.6) * 0.55,
    Math.max(size.x, size.y, size.z) * 0.18,
  );
  const rz = Math.max(
    Math.max(size.z, size.x * 0.6) * 0.55,
    Math.max(size.x, size.y, size.z) * 0.18,
  );

  const geo = new THREE.PlaneGeometry(rx * 2, rz * 2);
  geo.rotateX(-Math.PI / 2);

  const mat = new THREE.ShaderMaterial({
    transparent: true,
    depthWrite: false,
    uniforms: {
      uStrength: { value: 0.62 },
    },
    vertexShader: /* glsl */ `
      varying vec2 vQ;
      void main() {
        vQ = uv * 2.0 - 1.0;
        gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
      }
    `,
    fragmentShader: /* glsl */ `
      precision highp float;
      varying vec2 vQ;
      uniform float uStrength;
      void main() {
        float r = length(vQ);
        float a = 1.0 - smoothstep(0.0, 1.0, r);
        a = a * a * uStrength;
        if (a <= 0.001) discard;
        gl_FragColor = vec4(0.0, 0.0, 0.0, a);
      }
    `,
  });

  const mesh = new THREE.Mesh(geo, mat);
  mesh.position.set(center.x, box.min.y + Math.max(size.y, 1e-3) * 0.001, center.z);
  mesh.renderOrder = -1;
  return mesh;
}
