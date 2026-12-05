import { useEffect, useRef, useState } from "react";
import * as THREE from "three";
import { OrbitControls } from "three/examples/jsm/controls/OrbitControls.js";
import { GLTFLoader } from "three/examples/jsm/loaders/GLTFLoader.js";
import {
  createContactShadowMesh,
  createOotShaderMaterial,
  type OotMaterialExtras,
} from "../../lib/ootShaders";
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
}: ModelViewport3DProps) {
  const containerRef = useRef<HTMLDivElement>(null);
  const [webglError, setWebglError] = useState<string | null>(null);
  const [modelGen, setModelGen] = useState(0);

  const sceneRef = useRef<THREE.Scene | null>(null);
  const cameraRef = useRef<THREE.PerspectiveCamera | null>(null);
  const controlsRef = useRef<OrbitControls | null>(null);
  const rendererRef = useRef<THREE.WebGLRenderer | null>(null);
  const modelRootRef = useRef<THREE.Group | null>(null);
  const shadowMeshRef = useRef<THREE.Mesh | null>(null);
  const skeletonHelperRef = useRef<THREE.SkeletonHelper | null>(null);
  const wireframeMeshesRef = useRef<THREE.Mesh[]>([]);
  const ootMaterialsRef = useRef<THREE.ShaderMaterial[]>([]);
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

  // Initialize WebGL2 renderer & camera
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
    renderer.domElement.style.width = "100%";
    renderer.domElement.style.height = "100%";
    renderer.domElement.style.display = "block";
    container.innerHTML = "";
    container.appendChild(renderer.domElement);

    const scene = new THREE.Scene();
    const camera = new THREE.PerspectiveCamera(38, 1, 0.01, 500);
    camera.position.set(0, 1.2, 3.2);

    const controls = new OrbitControls(camera, renderer.domElement);
    controls.enableDamping = true;
    controls.dampingFactor = 0.08;
    controls.target.set(0, 0.9, 0);
    controls.update();

    // Create reusable gold attach-point gizmo marker for Equipment editor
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
      controls.dispose();
      renderer.dispose();
      rendererRef.current = null;
      sceneRef.current = null;
      cameraRef.current = null;
      controlsRef.current = null;
      gizmoGroupRef.current = null;
    };
  }, [options.light3d]);

  // Parse and mount primary character/item GLB
  useEffect(() => {
    const scene = sceneRef.current;
    const camera = cameraRef.current;
    const controls = controlsRef.current;
    if (!scene || !camera || !controls) return;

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

      if (modelRootRef.current) {
        scene.remove(modelRootRef.current);
        modelRootRef.current.traverse((obj) => {
          if (obj instanceof THREE.Mesh) {
            obj.geometry?.dispose();
            const mats = Array.isArray(obj.material) ? obj.material : [obj.material];
            for (const m of mats) m?.dispose();
          }
        });
        modelRootRef.current = null;
      }
      if (shadowMeshRef.current) {
        scene.remove(shadowMeshRef.current);
        shadowMeshRef.current.geometry.dispose();
        (shadowMeshRef.current.material as THREE.Material).dispose();
        shadowMeshRef.current = null;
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
    const loader = new GLTFLoader();
    loader.parse(
      glbBuffer,
      "",
      (gltf) => {
        if (cancelled || !sceneRef.current) return;

        const root = gltf.scene;
        const createdMats: THREE.ShaderMaterial[] = [];
        const wireMeshes: THREE.Mesh[] = [];
        const toAddWire: { parent: THREE.Object3D; wire: THREE.Mesh }[] = [];

        root.traverse((obj) => {
          if (!(obj instanceof THREE.Mesh)) return;
          const hiddenDefault = Boolean(obj.userData?.hiddenByDefault);
          obj.userData.hiddenByDefault = hiddenDefault;

          const origMat = Array.isArray(obj.material) ? obj.material[0] : obj.material;
          const extras: OotMaterialExtras = (origMat?.userData ?? {}) as OotMaterialExtras;
          const stdMat = origMat as THREE.MeshStandardMaterial | undefined;
          const hasVertexColors = Boolean(obj.geometry.getAttribute("color"));

          const ootMat = createOotShaderMaterial({
            name: origMat?.name || obj.name || "Material",
            albedoMap: stdMat?.map ?? null,
            constantColor: stdMat?.color ? stdMat.color.clone() : null,
            extras,
            hasVertexColors,
            useTextures: optionsRef.current.textured,
            showVertexColors: optionsRef.current.vertexColors,
          });

          if (extras.eyeLayer === "shadow") obj.renderOrder = 10;
          else if (extras.eyeLayer === "cornea") obj.renderOrder = 20;

          if (extras.hiddenByGameDraw || hiddenDefault) {
            obj.visible = false;
          }

          obj.material = ootMat;
          createdMats.push(ootMat);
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
        ootMaterialsRef.current = createdMats;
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
          const shadow = createContactShadowMesh(box);
          shadow.visible = optionsRef.current.shadow;
          scene.add(shadow);
          shadowMeshRef.current = shadow;

          const frameModel = () => {
            const center = new THREE.Vector3();
            const size = new THREE.Vector3();
            box.getCenter(center);
            box.getSize(size);
            const radius = Math.max(size.length() * 0.5, 0.25);
            const fovRad = (camera.fov * Math.PI) / 180;
            const dist = (radius / Math.sin(fovRad / 2)) * 1.15;
            camera.near = Math.max(0.005, dist * 0.002);
            camera.far = Math.max(100, dist * 20);
            camera.updateProjectionMatrix();
            controls.target.copy(center);
            camera.position.set(center.x, center.y + dist * 0.14, center.z + dist);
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

  // Sync display toggles
  useEffect(() => {
    for (const mat of ootMaterialsRef.current) {
      mat.uniforms.uUseTex.value = options.textured ? 1 : 0;
      const extras = mat.userData.ootExtras as OotMaterialExtras | undefined;
      const hasVC = Boolean(mat.userData.hasVertexColors);
      mat.uniforms.uVertexColour.value =
        options.vertexColors && hasVC && extras?.vertexColours ? 1 : 0;
    }
    if (shadowMeshRef.current) shadowMeshRef.current.visible = options.shadow;
    if (skeletonHelperRef.current) skeletonHelperRef.current.visible = options.skeleton;
    for (const wm of wireframeMeshesRef.current) {
      const src = wm.userData.sourceMesh as THREE.Mesh | undefined;
      wm.visible = options.wireframe && Boolean(src?.visible);
    }
  }, [options.textured, options.wireframe, options.skeleton, options.shadow, options.vertexColors]);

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
