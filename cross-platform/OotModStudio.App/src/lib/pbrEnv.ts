import * as THREE from "three";

export interface PbrEnvironmentHandle {
  envMap: THREE.Texture;
  dispose: () => void;
}

/**
 * Generates a procedural sunlit Hyrule Studio HDR environment map via PMREMGenerator.
 * Zero external HDR files required: blends an atmospheric sky/horizon/meadow gradient dome
 * with four HDR emissive studio softboxes so metallic surfaces (Master Sword steel & gold,
 * buckles, armor) catch crisp highlights while leather & cloth tunics get soft sky/ground fill.
 */
export function createHyruleStudioEnv(renderer: THREE.WebGLRenderer): PbrEnvironmentHandle {
  const pmrem = new THREE.PMREMGenerator(renderer);
  pmrem.compileEquirectangularShader();

  const envScene = new THREE.Scene();

  // 1. Atmospheric Sky + Horizon + Meadow Bounce Dome (linear HDR)
  const domeGeo = new THREE.SphereGeometry(24, 32, 16);
  const domeMat = new THREE.ShaderMaterial({
    side: THREE.BackSide,
    depthWrite: false,
    vertexShader: /* glsl */ `
      varying vec3 vDir;
      void main() {
        vDir = normalize(position);
        gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0);
      }
    `,
    fragmentShader: /* glsl */ `
      precision highp float;
      varying vec3 vDir;
      void main() {
        float y = clamp(vDir.y, -1.0, 1.0);
        vec3 zenith  = vec3(0.42, 0.68, 1.12);
        vec3 horizon = vec3(1.08, 0.94, 0.78);
        vec3 ground  = vec3(0.28, 0.25, 0.20);
        vec3 col = y >= 0.0
          ? mix(horizon, zenith, pow(y, 0.58))
          : mix(horizon * 0.62, ground, pow(-y, 0.52));
        gl_FragColor = vec4(col, 1.0);
      }
    `,
  });
  const dome = new THREE.Mesh(domeGeo, domeMat);
  envScene.add(dome);

  // 2. HDR Emissive Studio Softboxes for crisp metallic reflections
  const panels: {
    pos: [number, number, number];
    scale: [number, number, number];
    color: [number, number, number];
  }[] = [
    // Warm sunlit key softbox (upper front-left)
    { pos: [-7.5, 9.5, 8.0], scale: [6.5, 5.0, 1], color: [4.8, 4.35, 3.55] },
    // Cool sky fill panel (right)
    { pos: [10.0, 4.5, 5.5], scale: [7.5, 6.5, 1], color: [1.35, 1.85, 2.65] },
    // Hero golden rim strip (upper back-right)
    { pos: [6.0, 7.5, -9.5], scale: [8.0, 3.2, 1], color: [3.4, 3.05, 2.45] },
    // Subtle warm bounce card (below front)
    { pos: [0.0, -7.5, 5.0], scale: [10.0, 8.0, 1], color: [0.58, 0.52, 0.44] },
  ];

  const planeGeo = new THREE.PlaneGeometry(1, 1);
  const panelMats: THREE.Material[] = [];

  for (const p of panels) {
    const mat = new THREE.MeshBasicMaterial({
      color: new THREE.Color().setRGB(p.color[0], p.color[1], p.color[2], THREE.LinearSRGBColorSpace),
      side: THREE.DoubleSide,
    });
    panelMats.push(mat);
    const mesh = new THREE.Mesh(planeGeo, mat);
    mesh.position.set(p.pos[0], p.pos[1], p.pos[2]);
    mesh.scale.set(p.scale[0], p.scale[1], p.scale[2]);
    mesh.lookAt(0, 0, 0);
    envScene.add(mesh);
  }

  const rt = pmrem.fromScene(envScene, 0.035);
  const envMap = rt.texture;

  // Dispose temporary scene geometry & generator immediately; keep the baked PMREM render target
  domeGeo.dispose();
  domeMat.dispose();
  planeGeo.dispose();
  for (const m of panelMats) m.dispose();
  pmrem.dispose();

  return {
    envMap,
    dispose: () => {
      rt.dispose();
    },
  };
}
