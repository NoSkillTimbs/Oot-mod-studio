import { useEffect, useRef, useState } from "react";
import * as THREE from "three";
import { OrbitControls } from "three/examples/jsm/controls/OrbitControls.js";
import { GLTFLoader } from "three/examples/jsm/loaders/GLTFLoader.js";
import { createContactShadowMesh, createOotShaderMaterial, type OotMaterialExtras } from "../../lib/ootShaders";
import type { PreviewOptions } from "../../store/studioStore";

interface ModelViewport3DProps {
  glbBuffer: ArrayBuffer | null;
  loading?: boolean;
  error?: string | null;
  emptyLabel?: string;
  options: PreviewOptions;
  hiddenMeshes: Set<string>;
}

export function ModelViewport3D({
  glbBuffer,
  loading = false,
  error = null,
  emptyLabel = "Pick a model to preview it in 3D.",
  options,
  hiddenMeshes,
}: ModelViewport3DProps) {
  const containerRef = useRef<HTMLDivElement>(null);
  const [webglError, setWebglError] = useState<string | null>(null);

  // Refs for imperative Three.js scene objects
  const sceneRef = useRef<THREE.Scene | null>(null);
  const cameraRef = useRef<THREE.PerspectiveCamera | null>(null);
  const controlsRef = useRef<OrbitControls | null>(null);
  const rendererRef = useRef<THREE.WebGLRenderer | null>(null);
  const modelRootRef = useRef<THREE.Group | null>(null);
  const shadowMeshRef = useRef<THREE.Mesh | null>(null);
  const skeletonHelperRef = useRef<THREE.SkeletonHelper | null>(null);
  const wireframeGroupRef = useRef<THREE.Group | null>(null);
  const ootMaterialsRef = useRef<THREE.ShaderMaterial[]>([]);
  const frameModelRef = useRef<() => void>(() => {});
  const optionsRef = useRef(options);
  optionsRef.current = options;

  // Initialize WebGL2 renderer & camera once (or when light3d AA mode changes)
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

    sceneRef.current = scene;
    cameraRef.current = camera;
    controlsRef.current = controls;
    rendererRef.current = renderer;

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
    let lastFrame = 0;
    const right = new THREE.Vector3();
    const up = new THREE.Vector3();
    const back = new THREE.Vector3();
    const lightDir = new THREE.Vector3();

    const renderLoop = (now: number) => {
      rafId = requestAnimationFrame(renderLoop);
      if (optionsRef.current.light3d && now - lastFrame < 33) return;
      lastFrame = now;

      controls.update();

      // Camera-relative upper-left key light matching ModelViewport.DrawScene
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
    };
  }, [options.light3d]);

  // Parse and mount GLB whenever glbBuffer changes
  useEffect(() => {
    const scene = sceneRef.current;
    const camera = cameraRef.current;
    const controls = controlsRef.current;
    if (!scene || !camera || !controls) return;

    const cleanupPrevious = () => {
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
      if (wireframeGroupRef.current) {
        scene.remove(wireframeGroupRef.current);
        wireframeGroupRef.current.traverse((obj) => {
          if (obj instanceof THREE.LineSegments) {
            obj.geometry.dispose();
            (obj.material as THREE.Material).dispose();
          }
        });
        wireframeGroupRef.current = null;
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
        const wireGroup = new THREE.Group();
        wireGroup.visible = optionsRef.current.wireframe;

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

          // Lightweight wireframe overlay synced with mesh visibility
          const wireMat = new THREE.MeshBasicMaterial({
            color: 0x050505,
            wireframe: true,
            transparent: true,
            opacity: 0.42,
            depthTest: true,
          });
          const wireMesh = new THREE.Mesh(obj.geometry, wireMat);
          wireMesh.name = obj.name;
          wireMesh.userData.sourceMesh = obj;
          wireMesh.visible = obj.visible;
          wireGroup.add(wireMesh);
        });

        scene.add(root);
        scene.add(wireGroup);
        modelRootRef.current = root;
        wireframeGroupRef.current = wireGroup;
        ootMaterialsRef.current = createdMats;

        // Compute bounds & contact shadow
        root.updateMatrixWorld(true);
        const box = new THREE.Box3();
        root.traverse((obj) => {
          if (obj instanceof THREE.Mesh && obj.visible) {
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

        // Skeleton overlay
        const helper = new THREE.SkeletonHelper(root);
        helper.visible = optionsRef.current.skeleton;
        scene.add(helper);
        skeletonHelperRef.current = helper;
      },
      (err) => {
        if (!cancelled) {
          console.error("GLTFLoader parse failed:", err);
        }
      },
    );

    return () => {
      cancelled = true;
      cleanupPrevious();
    };
  }, [glbBuffer]);

  // Sync live display toggles without re-parsing GLB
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
    if (wireframeGroupRef.current) wireframeGroupRef.current.visible = options.wireframe;
  }, [options.textured, options.wireframe, options.skeleton, options.shadow, options.vertexColors]);

  // Sync hidden part checkboxes
  useEffect(() => {
    const root = modelRootRef.current;
    if (!root) return;
    root.traverse((obj) => {
      if (!(obj instanceof THREE.Mesh)) return;
      const defaultHidden = Boolean(obj.userData?.hiddenByDefault);
      const cleanName = obj.name.replace(/ \[hidden\]$/, "");
      obj.visible = !defaultHidden && !hiddenMeshes.has(cleanName) && !hiddenMeshes.has(obj.name);
    });
    if (wireframeGroupRef.current) {
      for (const child of wireframeGroupRef.current.children) {
        const src = child.userData.sourceMesh as THREE.Mesh | undefined;
        if (src) child.visible = src.visible;
      }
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
