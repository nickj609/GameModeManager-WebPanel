// The Skins page's 3D view, loaded by panel.js when someone opens it: one weapon, turned by dragging. Models and textures come
// from GitHub (Data/Skins3d.cs); three.js is the panel's own copy (js/three). Draws only when something changes.
import * as THREE from "./three/three.module.min.js";
import { OrbitControls } from "./three/OrbitControls.js";
import { GLTFLoader } from "./three/GLTFLoader.js";
import { RoomEnvironment } from "./three/RoomEnvironment.js";

// Parts a finish doesn't cover
const PLAIN = /bare_arm|scope|chargemeter/;

// Wear, roughly, for gloves and any weapon the panel has no game masks for: the finish comes off in noisy patches and fine scratches to the
// weapon's plain texture, more of it the higher the wear, and what's left gets duller. Cloth (gloves) only gets dirty.
const WEAR = `
#ifdef USE_MAP
    float wa = wearNoise(vMapUv * 9.0) * 0.55 + wearNoise(vMapUv * 34.0) * 0.3 + wearNoise(vMapUv * vec2(260.0, 46.0)) * 0.15;
    float amount = pow(wearLevel, 0.7), edge = mix(0.86, 0.46, amount);
    float off = smoothstep(edge - 0.02, edge + 0.04, wa);
    vec3 below = wearCloth ? diffuseColor.rgb * 0.45 : texture2D(wearBare, vMapUv).rgb;
    diffuseColor.rgb = mix(diffuseColor.rgb * (1.0 - 0.3 * amount), below, off * (wearCloth ? 0.7 : 1.0));
#endif`;
// Wear as the game does it (csgo_customweapon), from its own inputs (tools/wearmasks.ps1, skins3d/wear): the weapon's
// mask (R: how open a spot is, A: where it wears anyway) and the shared wear texture decide where the finish is gone,
// which spreads as wear rises; grunge gathers in the corners and over the whole finish as it gets worse
const REAL = `
#ifdef USE_MAP
    vec4 wearAo = texture2D(wearMask, vMapUv);
    float wearTex = texture2D(wearPaint, vWearUv * wearScale).r;
    float worn = smoothstep(0.58, 0.68, (wearAo.a + wearTex * wearAo.r) * (wearLevel * 6.0 + 1.0));
    vec3 grunge = texture2D(wearGrunge, vWearUv * wearScale).rgb;
    vec3 kept = diffuseColor.rgb * mix(vec3(1.0), grunge, pow(1.0 - wearAo.r, 4.0) * 0.25 + 0.75 * wearLevel);
    diffuseColor.rgb = mix(kept, texture2D(wearBare, vMapUv).rgb, worn);
#endif`;
const REAL_UNIFORMS = `
varying vec2 vWearUv;
uniform sampler2D wearMask;
uniform sampler2D wearPaint;
uniform sampler2D wearGrunge;
uniform float wearScale;
`;
const NOISE = `
uniform float wearLevel;
uniform bool wearCloth;
uniform sampler2D wearBare;
float wearHash(vec2 p) { p = fract(p * vec2(123.34, 456.21)); p += dot(p, p + 45.32); return fract(p.x * p.y); }
float wearNoise(vec2 p) {
    vec2 i = floor(p), f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(wearHash(i), wearHash(i + vec2(1.0, 0.0)), f.x), mix(wearHash(i + vec2(0.0, 1.0)), wearHash(i + vec2(1.0, 1.0)), f.x), f.y);
}
`;

// The panel's copy of the game's wear inputs (skins3d/wear): the list once, the shared textures once, a weapon's masks when
// it's opened. Null when the weapon has none, so it keeps the rough wear above
const WEARS = new URL("../skins3d/wear/", import.meta.url);
let wearList = null, wearShared = null;
async function gameWear(name, renderer) {
    wearList ??= fetch(new URL("wear.json", WEARS)).then((r) => (r.ok ? r.json() : {}));
    const scales = (await wearList)[name];
    if (!scales) return null;
    const loader = new THREE.TextureLoader();
    const load = async (file, colour) => {
        const map = await loader.loadAsync(new URL(file, WEARS).href);
        map.flipY = false;
        map.wrapS = map.wrapT = THREE.RepeatWrapping;
        map.anisotropy = Math.min(8, renderer.capabilities.getMaxAnisotropy());
        if (colour) map.colorSpace = THREE.SRGBColorSpace;
        return map;
    };
    wearShared ??= Promise.all([load("paint_wear.png", false), load("gun_grunge.png", true)]);
    const [paint, grunge] = await wearShared;
    const masks = {};
    await Promise.all(Object.entries(scales).map(async ([body, scale]) => {
        masks[body] = { texture: await load(name + "_" + body + ".png", false), scale };
    }));
    return { paint, grunge, masks };
}

export async function create(box, source, name, cloth) {
    const renderer = new THREE.WebGLRenderer({ alpha: true, antialias: true });
    renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
    renderer.toneMapping = THREE.NeutralToneMapping;   // Keeps a finish's colours as they are in its picture
    const scene = new THREE.Scene();
    const light = new THREE.PMREMGenerator(renderer);
    scene.environment = light.fromScene(new RoomEnvironment(), 0.04).texture;
    scene.environmentIntensity = 0.8;   // Bare metal shows mostly what it reflects: too little and guns look dark
    scene.environmentRotation.order = "YXZ";   // Turn (below) first, then this tilt, so the tilt goes round with the view
    scene.environmentRotation.x = 0.4;   // The reflected room tipped towards you: its bright top shows in the metal, not its dark floor
    light.dispose();
    const camera = new THREE.PerspectiveCamera(28, 1, 0.1, 1000);
    // The lights ride with the camera, as in an inspect view: whichever way the gun is turned, the side facing you is lit
    const sun = new THREE.DirectionalLight(0xffffff, 1);
    sun.position.set(2, 4, 5);
    camera.add(sun);
    const fill = new THREE.DirectionalLight(0xffffff, 0.35);   // Soft light from the front left, so no side facing you is in shadow
    fill.position.set(-3, 1, 4);
    camera.add(fill);
    scene.add(camera);
    const controls = new OrbitControls(camera, renderer.domElement);
    controls.enablePan = false;
    controls.enableDamping = true;

    let weapon;
    try {
        weapon = (await new GLTFLoader().loadAsync(source + "%5Bmodels%5D/" + name + ".glb")).scene;
    } catch (error) {
        controls.dispose();
        renderer.dispose();
        throw error;
    }
    // Guns carry two models: the old one first, then the one from CS2
    const bodies = weapon.children.length > 1 ? weapon.children.slice(0, 2) : [];
    const parts = [];
    weapon.traverse((part) => {
        if (!part.isMesh || PLAIN.test(part.material.name)) return;
        let body = "new";
        for (let one = part; one; one = one.parent) if (one === bodies[0]) body = "legacy";
        const paintUv = part.geometry.attributes.uv1 || part.geometry.attributes.uv;   // The finish's own coordinates
        if (paintUv) part.geometry.setAttribute("wearUv", paintUv);
        parts.push({ mesh: part, bare: part.material, body });
    });

    // The game's wear inputs for this weapon, when the panel has them (wear.json lists which, with each model's scale)
    const real = cloth ? null : await gameWear(name, renderer).catch(() => null);
    const stand = new THREE.Group();
    stand.add(weapon);
    scene.add(stand);

    let width = 0, reach = 1, queued = false;
    let startTurn = 0;
    function draw() {
        queued = false;
        if (controls.update()) queue();
        // The reflected room turns with the view as well, so every side shows the reflection the opening view has
        scene.environmentRotation.y = startTurn - controls.getAzimuthalAngle();
        renderer.render(scene, camera);
    }
    function queue() {
        if (!queued) { queued = true; requestAnimationFrame(draw); }
    }
    controls.addEventListener("change", queue);
    // The same gun looks a little dimmer against a light page, so the light theme gets a touch more exposure; follows the switch
    const lightUp = () => { renderer.toneMappingExposure = document.documentElement.dataset.theme === "light" ? 1.15 : 1; };
    lightUp();
    const themeWatch = new MutationObserver(() => {
        if (!renderer.domElement.isConnected) { themeWatch.disconnect(); return; }
        lightUp();
        queue();
    });
    themeWatch.observe(document.documentElement, { attributes: true, attributeFilter: ["data-theme"] });

    // Centred, a little off side on and from above, filling the box
    function frame() {
        weapon.position.set(0, 0, 0);
        stand.rotation.set(0, 0, 0);
        stand.updateMatrixWorld(true);   // Measured where it now is, not where the last skin left it
        const bounds = new THREE.Box3();
        weapon.traverse((part) => {
            let seen = true;
            for (let one = part; one; one = one.parent) seen = seen && one.visible;
            if (part.isMesh && seen) bounds.expandByObject(part);
        });
        const size = bounds.getSize(new THREE.Vector3());
        weapon.position.sub(bounds.getCenter(new THREE.Vector3()));
        const long = size.z > size.x;
        stand.rotation.y = long ? Math.PI / 2 : Math.PI;
        const across = long ? size.z : size.x;
        const half = Math.tan(THREE.MathUtils.degToRad(camera.fov / 2));
        reach = Math.max(across / 2 / (half * camera.aspect), size.y / 2 / half) * 1.3 + (long ? size.x : size.z) / 2;
        camera.near = reach / 100;
        camera.far = reach * 10;
        camera.position.setFromSphericalCoords(reach, 1.42, -0.3);
        camera.updateProjectionMatrix();
        controls.minDistance = reach * 0.3;
        controls.maxDistance = reach * 1.6;
        controls.target.set(0, 0, 0);
        controls.update();
        startTurn = controls.getAzimuthalAngle();
    }

    function resize() {
        if (!box.clientWidth || !box.clientHeight) return;
        const first = width === 0;
        width = box.clientWidth;
        renderer.setSize(width, box.clientHeight);
        camera.aspect = width / box.clientHeight;
        camera.updateProjectionMatrix();
        if (first) frame();
        queue();
    }

    const loader = new THREE.TextureLoader();
    loader.setCrossOrigin("anonymous");
    async function texture(file, colour) {
        const map = await loader.loadAsync(source + "%5Btextures%5D/" + name + "/" + file);
        map.flipY = false;
        map.wrapS = map.wrapT = THREE.RepeatWrapping;
        map.anisotropy = Math.min(8, renderer.capabilities.getMaxAnisotropy());
        if (colour) map.colorSpace = THREE.SRGBColorSpace;
        return map;
    }

    const level = { value: 0 };
    function wear(value) {
        level.value = value;
        queue();
    }

    let turn = 0, old = null, worn = [];
    // Shows a finish (0 = the plain weapon). A slower earlier pick never replaces a later one
    async function show(paint, flags) {
        const mine = ++turn;
        let maps = [];
        if (paint > 0) {
            const type = flags & 1 ? ".webp" : ".png";
            maps = await Promise.all([texture(paint + type, true), flags & 2 ? texture(paint + "_metal" + type, false) : null]);
            if (mine !== turn) {
                maps.forEach((map) => map && map.dispose());
                return false;
            }
        }
        worn.forEach((one) => one.dispose());
        worn = maps.filter(Boolean);
        parts.forEach((part) => {
            if (part.mesh.material !== part.bare) part.mesh.material.dispose();
            part.mesh.material = part.bare;
            if (!maps[0]) return;
            const skin = part.bare.clone();
            skin.map = maps[0];
            skin.color = new THREE.Color(0xffffff);
            skin.metalnessMap = maps[1];
            skin.metalness = maps[1] ? 0.6 : 0;   // At full metal a dark finish is a black mirror and shows almost nothing; 0.6 keeps the shine and its shades
            const mask = real && part.bare.map && real.masks[part.body];
            skin.customProgramCacheKey = () => (mask ? "wear-game" : "wear-rough");
            skin.onBeforeCompile = (shader) => {
                shader.uniforms.wearLevel = level;
                shader.uniforms.wearCloth = { value: cloth || !part.bare.map };
                shader.uniforms.wearBare = { value: part.bare.map };
                if (!mask) {
                    shader.fragmentShader = NOISE + shader.fragmentShader.replace("#include <map_fragment>", "#include <map_fragment>" + WEAR);
                    return;
                }
                shader.uniforms.wearMask = { value: mask.texture };
                shader.uniforms.wearPaint = { value: real.paint };
                shader.uniforms.wearGrunge = { value: real.grunge };
                shader.uniforms.wearScale = { value: mask.scale };
                shader.vertexShader = "attribute vec2 wearUv;\nvarying vec2 vWearUv;\n"
                    + shader.vertexShader.replace("#include <uv_vertex>", "#include <uv_vertex>\nvWearUv = wearUv;");
                shader.fragmentShader = NOISE + REAL_UNIFORMS + shader.fragmentShader.replace("#include <map_fragment>", "#include <map_fragment>" + REAL);
            };
            part.mesh.material = skin;
        });
        const legacy = (flags & 4) !== 0;
        bodies.forEach((body, i) => { body.visible = (i === 0) === legacy; });
        if (old !== legacy) {
            old = legacy;
            if (width) frame();
        }
        queue();
        return true;
    }

    box.appendChild(renderer.domElement);
    new ResizeObserver(resize).observe(box);
    resize();
    return { show, wear, fit: resize };   // Fit: after the box is shown, as it has no size while hidden
}
