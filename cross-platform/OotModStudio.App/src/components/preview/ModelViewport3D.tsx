import { useEffect, useRef, useState } from "react";
import * as THREE from "three";
import { OrbitControls } from "three/examples/jsm/controls/OrbitControls.js";
import { GLTFLoader } from "three/examples/jsm/loaders/GLTFLoader.js";
import {
  createContactShadowMesh,
  createOotShaderMaterial,
  materialPastelTint,
  type OotMaterialExtras,
} from "../../lib/ootShaders";
import { createHyruleStudioEnv, type PbrEnvironmentHandle } from "../../lib/pbrEnv";
import type { PreviewOptions } from "../../store/studioStore";

export interface AnimationPlaybackControl {
  playing: boolean;
  speed: number;
  loop: boolean;
  fps: number;
  seekFrame: number | null;
  seekNonce: number;
}

export interface EquipmentGizmoPreview {
  boneName: string;
  offsetCm: [number, number, number];
  turnDeg: [number, number, number];
}

interface DualMaterialEntry {
  mesh: THREE.Mesh;
  classicMat: THREE.ShaderMaterial;
  pbrMat: THREE.MeshStandardMaterial | null; // null for EyeLayer overlays (always use classicMat)
  pbrAlbedo: THREE.Texture | null;
  classicAlbedo: THREE.Texture | null;
  origColor: THREE.Color;
  pastelColor: THREE.Color;
  hasVertexColors: boolean;
  extras: OotMaterialExtras;
}

interface ModelViewport3DProps {
  glbBuffer: ArrayBuffer | null;
  animationGlbBuffer?: ArrayBuffer | null;
  animationControl?: AnimationPlaybackControl;
  onAnimationFrame?: (frame: number, totalFrames: number) => void;
  equipmentGizmo?: EquipmentGizmoPreview | null;
  loading?: boolean;
  error?: string | null;
  emptyLabel?: string;
  options: PreviewOptions;
  hiddenMeshes: Set<string>;
  cameraYawDeg?: number;
  cameraPitchDeg?: number;
}

export function ModelViewport3D({
  glbBuffer,
  animationGlbBuffer = null,
  animationControl,
  onAnimationFrame,
  equipmentGizmo = null,
  loading = false,
  error = null,
  emptyLabel = "Pick a model to preview it in 3D.",
  options,
  hiddenMeshes,
  cameraYawDeg = 0,
  cameraPitchDeg = 8,
}: ModelViewport3DProps) {
  const containerRef = useRef<HTMLDivElement>(null);
  const [webglError, setWebglError] = useState<string | null>(null);
  const [modelGen, setModelGen] = useState(0);

  const sceneRef = useRef<THREE.Scene | null>(null);
  const cameraRef = useRef<THREE.PerspectiveCamera | null>(null);
  const controlsRef = useRef<OrbitControls | null>(null);
  const rendererRef = useRef<THREE.WebGLRenderer | null>(null);
  const pbrEnvRef = useRef<PbrEnvironmentHandle | null>(null);
  const pbrRigRef = useRef<{
    group: THREE.Group;
    keyLight: THREE.DirectionalLight;
    rimLight: THREE.DirectionalLight;
    fillLight: THREE.HemisphereLight;
  } | null>(null);

  const modelRootRef = useRef<THREE.Group | null>(null);
  const classicShadowRef = useRef<THREE.Mesh | null>(null);
  const pbrShadowPlaneRef = useRef<THREE.Mesh | null>(null);
  const skeletonHelperRef = useRef<THREE.SkeletonHelper | null>(null);
  const wireframeMeshesRef = useRef<THREE.Mesh[]>([]);
  const ootMaterialsRef = useRef<THREE.ShaderMaterial[]>([]);
  const dualEntriesRef = useRef<DualMaterialEntry[]>([]);
  const mixerRef = useRef<THREE.AnimationMixer | null>(null);
  const activeActionRef = useRef<THREE.AnimationAction | null>(null);
  const clipDurationRef = useRef<number>(0);
  const gizmoGroupRef = useRef<THREE.Group | null>(null);
  const frameModelRef = useRef<() => void>(() => {});

  const optionsRef = useRef(options);
  optionsRef.current = options;
  const animControlRef = useRef(animationControl);
  animControlRef.current = animationControl;
  const onAnimFrameRef = useRef(onAnimationFrame);
  onAnimFrameRef.current = onAnimationFrame;
  const gizmoRef = useRef(equipmentGizmo);
  gizmoRef.current = equipmentGizmo;
  const cameraAngleRef = useRef({ yawDeg: cameraYawDeg, pitchDeg: cameraPitchDeg });
  cameraAngleRef.current = { yawDeg: cameraYawDeg, pitchDeg: cameraPitchDeg };

  // Initialize WebGL2 renderer, procedural Hyrule HDR IBL, PBR light rig, & camera
  useEffect(() => {
    const container = containerRef.current;
    if (!container) return;

    let renderer: THREE.WebGLRenderer;
    try {
      renderer = new THREE.WebGLRenderer({
        antialias: !options.light3d,
        alpha: true,
        powerPreference: options.light3d ? "low-power" : "high-performance",
      });
    } catch (err) {
      setWebglError(err instanceof Error ? err.message : "WebGL2 unavailable");
      return;
    }

    setWebglError(null);
    renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, options.light3d ? 1.5 : 2));
    renderer.setClearColor(0x000000, 0);
    renderer.outputColorSpace = THREE.SRGBColorSpace;
    renderer.shadowMap.enabled = true;
    renderer.shadowMap.type = THREE.PCFSoftShadowMap;
    renderer.toneMapping = optionsRef.current.pbr
      ? THREE.ACESFilmicToneMapping
      : THREE.NoToneMapping;
    renderer.toneMappingExposure = 1.1;

    renderer.domElement.style.width = "100%";
    renderer.domElement.style.height = "100%";
    renderer.domElement.style.display = "block";
    container.innerHTML = "";
    container.appendChild(renderer.domElement);

    const scene = new THREE.Scene();

    // Procedural sunlit Hyrule studio IBL (zero external HDR assets)
    const envHandle = createHyruleStudioEnv(renderer);
    pbrEnvRef.current = envHandle;
    scene.environment = optionsRef.current.pbr ? envHandle.envMap : null;

    // 3-point PBR studio light rig (toggled with Game PBR mode)
    const pbrRigGroup = new THREE.Group();
    const shadowMapDim = options.light3d ? 1024 : 2048;

    const keyLight = new THREE.DirectionalLight(0xfff4e0, 2.25);
    keyLight.position.set(-2.4, 4.2, 3.0);
    keyLight.castShadow = true;
    keyLight.shadow.mapSize.set(shadowMapDim, shadowMapDim);
    keyLight.shadow.bias = -0.0004;
    keyLight.shadow.normalBias = 0.025;
    keyLight.shadow.radius = 2.5;
    pbrRigGroup.add(keyLight);
    pbrRigGroup.add(keyLight.target);

    const fillLight = new THREE.HemisphereLight(0xb8d4ff, 0x5c4c3b, 0.52);
    pbrRigGroup.add(fillLight);

    const rimLight = new THREE.DirectionalLight(0xe4f0ff, 0.92);
    rimLight.position.set(2.8, 2.4, -3.2);
    pbrRigGroup.add(rimLight);
    pbrRigGroup.add(rimLight.target);

    pbrRigGroup.visible = optionsRef.current.pbr;
    scene.add(pbrRigGroup);
    pbrRigRef.current = { group: pbrRigGroup, keyLight, rimLight, fillLight };

    const camera = new THREE.PerspectiveCamera(38, 1, 0.01, 500);
    camera.position.set(0, 1.2, 3.2);

    const controls = new OrbitControls(camera, renderer.domElement);
    controls.enableDamping = true;
    controls.dampingFactor = 0.08;
    controls.target.set(0, 0.9, 0);
    controls.update();

    // Reusable gold attach-point gizmo marker for Equipment editor
    const gizmoGroup = new THREE.Group();
    gizmoGroup.visible = false;
    const sphere = new THREE.Mesh(
      new THREE.SphereGeometry(0.032, 16, 16),
      new THREE.MeshBasicMaterial({ color: 0xe8c470, depthTest: false }),
    );
    sphere.renderOrder = 100;
    const axes = new THREE.AxesHelper(0.18);
    axes.renderOrder = 100;
    gizmoGroup.add(sphere, axes);
    scene.add(gizmoGroup);

    sceneRef.current = scene;
    cameraRef.current = camera;
    controlsRef.current = controls;
    rendererRef.current = renderer;
    gizmoGroupRef.current = gizmoGroup;

    const handleResize = () => {
      const w = Math.max(1, container.clientWidth);
      const h = Math.max(1, container.clientHeight);
      camera.aspect = w / h;
      camera.updateProjectionMatrix();
      renderer.setSize(w, h, false);
    };
    handleResize();
    const ro = new ResizeObserver(handleResize);
    ro.observe(container);

    const onKeyDown = (e: KeyboardEvent) => {
      if ((e.key === "f" || e.key === "F") && !e.metaKey && !e.ctrlKey && !e.altKey) {
        const tag = (document.activeElement as HTMLElement | null)?.tagName;
        if (tag === "INPUT" || tag === "TEXTAREA" || tag === "SELECT") return;
        frameModelRef.current();
      }
    };
    const onDblClick = () => frameModelRef.current();
    window.addEventListener("keydown", onKeyDown);
    renderer.domElement.addEventListener("dblclick", onDblClick);

    let rafId = 0;
    let lastRender = performance.now();
    let lastTick = performance.now();
    let lastReportedFrame = -1;
    const right = new THREE.Vector3();
    const up = new THREE.Vector3();
    const back = new THREE.Vector3();
    const lightDir = new THREE.Vector3();
    const boneWorldPos = new THREE.Vector3();
    const boneWorldQuat = new THREE.Quaternion();
    const boneWorldScale = new THREE.Vector3();
    const localOffset = new THREE.Vector3();
    const localEuler = new THREE.Euler(0, 0, 0, "XYZ");
    const localQuat = new THREE.Quaternion();

    const renderLoop = (now: number) => {
      rafId = requestAnimationFrame(renderLoop);
      if (optionsRef.current.light3d && now - lastRender < 33) return;
      const dt = Math.min(0.1, (now - lastTick) / 1000);
      lastTick = now;
      lastRender = now;

      // Advance AnimationMixer when playing
      const mixer = mixerRef.current;
      const action = activeActionRef.current;
      const ctrl = animControlRef.current;
      if (mixer && action && ctrl) {
        const fps = Math.max(1, ctrl.fps || 30);
        const totalFrames = Math.max(1, Math.round(clipDurationRef.current * fps));
        if (ctrl.playing) {
          mixer.update(dt * (ctrl.speed || 1));
          const curFrame = Math.min(totalFrames, Math.floor(action.time * fps));
          if (curFrame !== lastReportedFrame) {
            lastReportedFrame = curFrame;
            onAnimFrameRef.current?.(curFrame, totalFrames);
          }
        }
      }

      // Update interactive equipment attach-point gizmo on the target bone
      const gizmo = gizmoRef.current;
      const root = modelRootRef.current;
      if (gizmo && root && gizmoGroupRef.current) {
        const bone = root.getObjectByName(gizmo.boneName);
        if (bone) {
          bone.updateWorldMatrix(true, false);
          bone.matrixWorld.decompose(boneWorldPos, boneWorldQuat, boneWorldScale);
          localOffset.set(
            gizmo.offsetCm[0] / 100,
            gizmo.offsetCm[1] / 100,
            gizmo.offsetCm[2] / 100,
          );
          localOffset.applyQuaternion(boneWorldQuat);
          localEuler.set(
            THREE.MathUtils.degToRad(gizmo.turnDeg[0]),
            THREE.MathUtils.degToRad(gizmo.turnDeg[1]),
            THREE.MathUtils.degToRad(gizmo.turnDeg[2]),
          );
          localQuat.setFromEuler(localEuler);
          gizmoGroupRef.current.position.copy(boneWorldPos).add(localOffset);
          gizmoGroupRef.current.quaternion.copy(boneWorldQuat).multiply(localQuat);
          gizmoGroupRef.current.visible = true;
        } else {
          gizmoGroupRef.current.visible = false;
        }
      } else if (gizmoGroupRef.current) {
        gizmoGroupRef.current.visible = false;
      }

      controls.update();

      // Update camera-relative key light direction for Classic & EyeLayer shaders
      camera.matrixWorld.extractBasis(right, up, back);
      lightDir
        .set(0, 0, 0)
        .addScaledVector(right, -0.45)
        .addScaledVector(up, 0.75)
        .addScaledVector(back, 0.6)
        .normalize();

      for (const mat of ootMaterialsRef.current) {
        mat.uniforms.uLightDir.value.copy(lightDir);
      }

      renderer.render(scene, camera);
    };
    rafId = requestAnimationFrame(renderLoop);

    return () => {
      cancelAnimationFrame(rafId);
      ro.disconnect();
      window.removeEventListener("keydown", onKeyDown);
      renderer.domElement.removeEventListener("dblclick", onDblClick);
      envHandle.dispose();
      pbrEnvRef.current = null;
      pbrRigRef.current = null;
      controls.dispose();
      renderer.dispose();
      rendererRef.current = null;
      sceneRef.current = null;
      cameraRef.current = null;
      controlsRef.current = null;
      gizmoGroupRef.current = null;
    };
  }, [options.light3d]);

  // Parse and mount primary character/item GLB with dual Game PBR + Classic materials
  useEffect(() => {
    const scene = sceneRef.current;
    const camera = cameraRef.current;
    const controls = controlsRef.current;
    const renderer = rendererRef.current;
    if (!scene || !camera || !controls || !renderer) return;

    const cleanupPrevious = () => {
      if (mixerRef.current) {
        mixerRef.current.stopAllAction();
        mixerRef.current = null;
      }
      activeActionRef.current = null;
      clipDurationRef.current = 0;

      for (const wm of wireframeMeshesRef.current) {
        wm.parent?.remove(wm);
        (wm.material as THREE.Material).dispose();
      }
      wireframeMeshesRef.current = [];

      for (const pair of dualEntriesRef.current) {
        pair.classicMat.dispose();
        pair.pbrMat?.dispose();
        pair.classicAlbedo?.dispose();
      }
      dualEntriesRef.current = [];

      if (modelRootRef.current) {
        scene.remove(modelRootRef.current);
        modelRootRef.current.traverse((obj) => {
          if (obj instanceof THREE.Mesh) {
            obj.geometry?.dispose();
          }
        });
        modelRootRef.current = null;
      }
      if (classicShadowRef.current) {
        scene.remove(classicShadowRef.current);
        classicShadowRef.current.geometry.dispose();
        (classicShadowRef.current.material as THREE.Material).dispose();
        classicShadowRef.current = null;
      }
      if (pbrShadowPlaneRef.current) {
        scene.remove(pbrShadowPlaneRef.current);
        pbrShadowPlaneRef.current.geometry.dispose();
        (pbrShadowPlaneRef.current.material as THREE.Material).dispose();
        pbrShadowPlaneRef.current = null;
      }
      if (skeletonHelperRef.current) {
        scene.remove(skeletonHelperRef.current);
        skeletonHelperRef.current.dispose();
        skeletonHelperRef.current = null;
      }
      ootMaterialsRef.current = [];
    };

    cleanupPrevious();
    if (!glbBuffer) return;

    let cancelled = false;
    const maxAniso = Math.min(8, renderer.capabilities.getMaxAnisotropy());
    const loader = new GLTFLoader();
    loader.parse(
      glbBuffer,
      "",
      (gltf) => {
        if (cancelled || !sceneRef.current) return;

        const root = gltf.scene;
        const createdClassicMats: THREE.ShaderMaterial[] = [];
        const dualEntries: DualMaterialEntry[] = [];
        const wireMeshes: THREE.Mesh[] = [];
        const toAddWire: { parent: THREE.Object3D; wire: THREE.Mesh }[] = [];
        const usePbr = optionsRef.current.pbr;

        root.traverse((obj) => {
          if (!(obj instanceof THREE.Mesh)) return;
          const hiddenDefault = Boolean(obj.userData?.hiddenByDefault);
          obj.userData.hiddenByDefault = hiddenDefault;

          const origMat = Array.isArray(obj.material) ? obj.material[0] : obj.material;
          const extras: OotMaterialExtras = (origMat?.userData ?? {}) as OotMaterialExtras;
          const stdMat = origMat as THREE.MeshStandardMaterial | undefined;
          const hasVertexColors = Boolean(obj.geometry.getAttribute("color"));
          const matName = origMat?.name || obj.name || "Material";
          const isEyeLayer = extras.eyeLayer === "shadow" || extras.eyeLayer === "cornea";

          // Clone lightweight Texture wrapper for Classic (NoColorSpace) so PBR keeps SRGBColorSpace intact!
          const pbrAlbedo = stdMat?.map ?? null;
          let classicAlbedo: THREE.Texture | null = null;
          if (pbrAlbedo) {
            pbrAlbedo.colorSpace = THREE.SRGBColorSpace;
            pbrAlbedo.anisotropy = maxAniso;
            pbrAlbedo.needsUpdate = true;
            classicAlbedo = pbrAlbedo.clone();
            classicAlbedo.colorSpace = THREE.NoColorSpace;
            classicAlbedo.needsUpdate = true;
          }

          const classicMat = createOotShaderMaterial({
            name: matName,
            albedoMap: classicAlbedo,
            constantColor: stdMat?.color ? stdMat.color.clone() : null,
            extras,
            hasVertexColors,
            useTextures: optionsRef.current.textured,
            showVertexColors: optionsRef.current.vertexColors,
          });
          // EyeLayer overlays must bypass ACESFilmic tone mapping so lid shadow & cornea Fresnel stay crisp
          if (isEyeLayer) {
            classicMat.toneMapped = false;
          }

          let pbrMat: THREE.MeshStandardMaterial | null = null;
          const origColor = stdMat?.color ? stdMat.color.clone() : new THREE.Color(1, 1, 1);
          const tintVec = materialPastelTint(matName);
          const pastelColor = new THREE.Color().setRGB(
            tintVec.x,
            tintVec.y,
            tintVec.z,
            THREE.LinearSRGBColorSpace,
          );

          if (!isEyeLayer) {
            const hasPbrPackedMap = Boolean(stdMat?.roughnessMap || stdMat?.metalnessMap);
            if (stdMat?.normalMap) {
              stdMat.normalMap.anisotropy = maxAniso;
            }
            const showVc =
              optionsRef.current.vertexColors &&
              hasVertexColors &&
              Boolean(extras.vertexColours);

            pbrMat = new THREE.MeshStandardMaterial({
              name: `${matName}_PBR`,
              map: optionsRef.current.textured ? pbrAlbedo : null,
              color: optionsRef.current.textured ? origColor : pastelColor,
              normalMap: stdMat?.normalMap ?? null,
              normalScale: new THREE.Vector2(1, 1),
              roughnessMap: stdMat?.roughnessMap ?? null,
              metalnessMap: stdMat?.metalnessMap ?? null,
              roughness: hasPbrPackedMap
                ? (stdMat?.roughness ?? 1.0)
                : Math.max(stdMat?.roughness ?? 0.85, 0.72),
              metalness: hasPbrPackedMap
                ? (stdMat?.metalness ?? 1.0)
                : Math.min(stdMat?.metalness ?? 0.0, 0.1),
              aoMap: stdMat?.aoMap ?? null,
              aoMapIntensity: stdMat?.aoMapIntensity ?? 0.72,
              emissiveMap: stdMat?.emissiveMap ?? null,
              emissive: stdMat?.emissive
                ? stdMat.emissive.clone()
                : new THREE.Color(0x000000),
              emissiveIntensity: stdMat?.emissiveMap ? 1.25 : 1.0,
              side: THREE.DoubleSide,
              alphaTest: extras.alphaTest ? (extras.alphaRef ?? 0.5) : 0.0,
              transparent: Boolean(extras.translucent && !extras.alphaTest),
              vertexColors: showVc,
              envMapIntensity: 1.05,
            });
            obj.castShadow = !extras.translucent;
            obj.receiveShadow = true;
          } else {
            obj.castShadow = false;
            obj.receiveShadow = false;
            if (extras.eyeLayer === "shadow") obj.renderOrder = 10;
            else if (extras.eyeLayer === "cornea") obj.renderOrder = 20;
          }

          if (extras.hiddenByGameDraw || hiddenDefault) {
            obj.visible = false;
          }

          obj.material = usePbr && pbrMat ? pbrMat : classicMat;
          createdClassicMats.push(classicMat);
          dualEntries.push({
            mesh: obj,
            classicMat,
            pbrMat,
            pbrAlbedo,
            classicAlbedo,
            origColor,
            pastelColor,
            hasVertexColors,
            extras,
          });
          origMat?.dispose();

          // Skinned-aware wireframe overlay so wireframe follows live AnimationMixer poses!
          const wireMat = new THREE.MeshBasicMaterial({
            color: 0x050505,
            wireframe: true,
            transparent: true,
            opacity: 0.42,
            depthTest: true,
          });
          let wireMesh: THREE.Mesh;
          if (obj instanceof THREE.SkinnedMesh) {
            const sm = new THREE.SkinnedMesh(obj.geometry, wireMat);
            sm.bind(obj.skeleton, obj.bindMatrix);
            wireMesh = sm;
          } else {
            wireMesh = new THREE.Mesh(obj.geometry, wireMat);
          }
          wireMesh.position.copy(obj.position);
          wireMesh.quaternion.copy(obj.quaternion);
          wireMesh.scale.copy(obj.scale);
          wireMesh.userData.sourceMesh = obj;
          wireMesh.userData.isWireframeOverlay = true;
          wireMesh.visible = optionsRef.current.wireframe && obj.visible;
          if (obj.parent) {
            toAddWire.push({ parent: obj.parent, wire: wireMesh });
            wireMeshes.push(wireMesh);
          }
        });

        for (const { parent, wire } of toAddWire) {
          parent.add(wire);
        }

        scene.add(root);
        modelRootRef.current = root;
        wireframeMeshesRef.current = wireMeshes;
        ootMaterialsRef.current = createdClassicMats;
        dualEntriesRef.current = dualEntries;
        mixerRef.current = new THREE.AnimationMixer(root);

        root.updateMatrixWorld(true);
        const box = new THREE.Box3();
        root.traverse((obj) => {
          if (obj instanceof THREE.Mesh && !obj.userData.isWireframeOverlay && obj.visible) {
            box.expandByObject(obj);
          }
        });
        if (box.isEmpty()) box.setFromObject(root);

        if (!box.isEmpty()) {
          const center = new THREE.Vector3();
          const size = new THREE.Vector3();
          box.getCenter(center);
          box.getSize(size);
          const radius = Math.max(size.length() * 0.5, 0.25);

          // Classic soft radial contact shadow quad
          const classicShadow = createContactShadowMesh(box);
          classicShadow.visible = !optionsRef.current.pbr && optionsRef.current.shadow;
          scene.add(classicShadow);
          classicShadowRef.current = classicShadow;

          // PBR real-time PCFSoft shadow-receiving ground plane (tracks animated poses!)
          const planeSpan = Math.max(radius * 6.5, 4.0);
          const shadowPlane = new THREE.Mesh(
            new THREE.PlaneGeometry(planeSpan, planeSpan),
            new THREE.ShadowMaterial({ opacity: 0.34, transparent: true, depthWrite: false }),
          );
          shadowPlane.rotation.x = -Math.PI / 2;
          shadowPlane.position.set(center.x, box.min.y + Math.max(size.y, 1e-3) * 0.001, center.z);
          shadowPlane.receiveShadow = true;
          shadowPlane.renderOrder = -1;
          shadowPlane.visible = optionsRef.current.pbr && optionsRef.current.shadow;
          scene.add(shadowPlane);
          pbrShadowPlaneRef.current = shadowPlane;

          // Fit key & rim lights tightly to model bounds (generous margin for animated swings/backflips)
          if (pbrRigRef.current) {
            const { keyLight, rimLight } = pbrRigRef.current;
            const lightDist = Math.max(radius * 4.5, 2.5);
            keyLight.position.set(
              center.x - lightDist * 0.52,
              center.y + lightDist * 0.92,
              center.z + lightDist * 0.68,
            );
            keyLight.target.position.copy(center);
            keyLight.target.updateMatrixWorld();

            const half = Math.max(radius * 2.15, 0.8);
            keyLight.shadow.camera.left = -half;
            keyLight.shadow.camera.right = half;
            keyLight.shadow.camera.top = half;
            keyLight.shadow.camera.bottom = -half;
            keyLight.shadow.camera.near = Math.max(0.05, lightDist * 0.15);
            keyLight.shadow.camera.far = lightDist * 3.5;
            keyLight.shadow.camera.updateProjectionMatrix();

            rimLight.position.set(
              center.x + lightDist * 0.65,
              center.y + lightDist * 0.55,
              center.z - lightDist * 0.78,
            );
            rimLight.target.position.copy(center);
            rimLight.target.updateMatrixWorld();
          }

          const frameModel = () => {
            const fovRad = (camera.fov * Math.PI) / 180;
            const dist = (radius / Math.sin(fovRad / 2)) * 1.15;
            const yawRad = THREE.MathUtils.degToRad(cameraAngleRef.current.yawDeg);
            const pitchRad = THREE.MathUtils.degToRad(cameraAngleRef.current.pitchDeg);
            camera.near = Math.max(0.005, dist * 0.002);
            camera.far = Math.max(100, dist * 20);
            camera.updateProjectionMatrix();
            controls.target.copy(center);
            camera.position.set(
              center.x + Math.sin(yawRad) * Math.cos(pitchRad) * dist,
              center.y + Math.sin(pitchRad) * dist,
              center.z + Math.cos(yawRad) * Math.cos(pitchRad) * dist,
            );
            controls.update();
          };
          frameModelRef.current = frameModel;
          frameModel();
        }

        const helper = new THREE.SkeletonHelper(root);
        helper.visible = optionsRef.current.skeleton;
        scene.add(helper);
        skeletonHelperRef.current = helper;
        setModelGen((g) => g + 1);
      },
      (err) => {
        if (!cancelled) console.error("GLTFLoader parse failed:", err);
      },
    );

    return () => {
      cancelled = true;
      cleanupPrevious();
    };
  }, [glbBuffer]);

  // Bind animation GLB clip onto the active character's AnimationMixer
  useEffect(() => {
    const mixer = mixerRef.current;
    if (!mixer) return;
    mixer.stopAllAction();
    activeActionRef.current = null;
    clipDurationRef.current = 0;

    if (!animationGlbBuffer) {
      modelRootRef.current?.traverse((obj) => {
        if (obj instanceof THREE.SkinnedMesh && obj.skeleton) {
          obj.skeleton.pose();
        }
      });
      return;
    }

    let cancelled = false;
    const loader = new GLTFLoader();
    loader.parse(
      animationGlbBuffer,
      "",
      (gltf) => {
        if (cancelled || !mixerRef.current) return;
        const clip = gltf.animations[0];
        if (!clip) return;
        const action = mixerRef.current.clipAction(clip);
        const ctrl = animControlRef.current;
        action.setLoop(
          ctrl?.loop === false ? THREE.LoopOnce : THREE.LoopRepeat,
          ctrl?.loop === false ? 1 : Infinity,
        );
        action.clampWhenFinished = true;
        action.play();
        activeActionRef.current = action;
        clipDurationRef.current = clip.duration;
        const fps = Math.max(1, ctrl?.fps || 30);
        const totalFrames = Math.max(1, Math.round(clip.duration * fps));
        mixerRef.current.setTime(0);
        onAnimFrameRef.current?.(0, totalFrames);
      },
      (err) => {
        if (!cancelled) console.error("Animation GLB parse failed:", err);
      },
    );

    return () => {
      cancelled = true;
    };
  }, [animationGlbBuffer, modelGen]);

  // Sync loop mode & explicit frame seek
  useEffect(() => {
    const action = activeActionRef.current;
    const mixer = mixerRef.current;
    if (!action || !mixer || !animationControl) return;
    action.setLoop(
      animationControl.loop ? THREE.LoopRepeat : THREE.LoopOnce,
      animationControl.loop ? Infinity : 1,
    );
    if (animationControl.seekFrame != null) {
      const fps = Math.max(1, animationControl.fps || 30);
      action.time = Math.min(clipDurationRef.current, animationControl.seekFrame / fps);
      mixer.update(0);
    }
  }, [
    animationControl?.loop,
    animationControl?.seekFrame,
    animationControl?.seekNonce,
    animationControl?.fps,
  ]);

  // Instant zero-reload sync for Game PBR / Classic & all viewport display toggles
  useEffect(() => {
    const renderer = rendererRef.current;
    const scene = sceneRef.current;
    if (renderer) {
      renderer.toneMapping = options.pbr
        ? THREE.ACESFilmicToneMapping
        : THREE.NoToneMapping;
      renderer.toneMappingExposure = 1.1;
    }
    if (scene) {
      scene.environment = options.pbr ? (pbrEnvRef.current?.envMap ?? null) : null;
    }
    if (pbrRigRef.current) {
      pbrRigRef.current.group.visible = options.pbr;
    }

    for (const pair of dualEntriesRef.current) {
      // Classic material uniforms
      pair.classicMat.uniforms.uUseTex.value = options.textured ? 1 : 0;
      const showVc =
        options.vertexColors && pair.hasVertexColors && Boolean(pair.extras.vertexColours);
      pair.classicMat.uniforms.uVertexColour.value = showVc ? 1 : 0;

      // PBR material sync + instant swap
      if (pair.pbrMat) {
        const nextMap = options.textured ? pair.pbrAlbedo : null;
        if (pair.pbrMat.map !== nextMap) {
          pair.pbrMat.map = nextMap;
          pair.pbrMat.needsUpdate = true;
        }
        pair.pbrMat.color.copy(options.textured ? pair.origColor : pair.pastelColor);
        if (pair.pbrMat.vertexColors !== showVc) {
          pair.pbrMat.vertexColors = showVc;
          pair.pbrMat.needsUpdate = true;
        }
        pair.mesh.material = options.pbr ? pair.pbrMat : pair.classicMat;
      } else {
        // EyeLayer overlays always stay on classicMat
        pair.mesh.material = pair.classicMat;
      }
    }

    if (classicShadowRef.current) {
      classicShadowRef.current.visible = !options.pbr && options.shadow;
    }
    if (pbrShadowPlaneRef.current) {
      pbrShadowPlaneRef.current.visible = options.pbr && options.shadow;
    }
    if (skeletonHelperRef.current) {
      skeletonHelperRef.current.visible = options.skeleton;
    }
    for (const wm of wireframeMeshesRef.current) {
      const src = wm.userData.sourceMesh as THREE.Mesh | undefined;
      wm.visible = options.wireframe && Boolean(src?.visible);
    }
  }, [
    options.pbr,
    options.textured,
    options.wireframe,
    options.skeleton,
    options.shadow,
    options.vertexColors,
    modelGen,
  ]);

  // Sync hidden part checkboxes
  useEffect(() => {
    const root = modelRootRef.current;
    if (!root) return;
    root.traverse((obj) => {
      if (!(obj instanceof THREE.Mesh) || obj.userData.isWireframeOverlay) return;
      const defaultHidden = Boolean(obj.userData?.hiddenByDefault);
      const cleanName = obj.name.replace(/ \[hidden\]$/, "");
      obj.visible = !defaultHidden && !hiddenMeshes.has(cleanName) && !hiddenMeshes.has(obj.name);
    });
    for (const wm of wireframeMeshesRef.current) {
      const src = wm.userData.sourceMesh as THREE.Mesh | undefined;
      wm.visible = optionsRef.current.wireframe && Boolean(src?.visible);
    }
  }, [hiddenMeshes, glbBuffer]);

  return (
    <div className="relative w-full h-full">
      <div ref={containerRef} className="w-full h-full cursor-grab active:cursor-grabbing" />

      {(webglError || error || loading || !glbBuffer) && (
        <div className="absolute inset-0 flex flex-col items-center justify-center p-6 text-center pointer-events-none">
          {webglError ? (
            <div className="text-sm font-semibold" style={{ color: "var(--bad)" }}>
              3D preview unavailable ({webglError})
            </div>
          ) : error ? (
            <div className="text-xs max-w-sm leading-relaxed" style={{ color: "var(--warn)" }}>
              {error}
            </div>
          ) : loading ? (
            <div className="flex flex-col items-center gap-2.5">
              <div className="magic-meter-track w-44">
                <div className="magic-meter-indeterminate" />
              </div>
              <span className="text-xs" style={{ color: "var(--muted)" }}>
                Building 3D preview &amp; decoding textures…
              </span>
            </div>
          ) : (
            <div className="text-xs max-w-xs leading-relaxed" style={{ color: "var(--muted)" }}>
              {emptyLabel}
            </div>
          )}
        </div>
      )}
    </div>
  );
}
