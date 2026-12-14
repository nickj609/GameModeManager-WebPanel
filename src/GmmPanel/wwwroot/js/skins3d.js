// The Skins page's 3D view, loaded by panel.js when someone opens it: one weapon, turned by dragging. Models and textures come
// from GitHub (Data/Skins3d.cs); three.js is the panel's own copy (js/three). Draws only when something changes.
import * as THREE from "./three/three.module.min.js";
import { OrbitControls } from "./three/OrbitControls.js";
import { GLTFLoader } from "./three/GLTFLoader.js";
import { RoomEnvironment } from "./three/RoomEnvironment.js";

// Parts a finish doesn't cover
const PLAIN = /bare_arm|scope|chargemeter/;

// Wear, roughly: the game's own masks aren't in these files, so the finish comes off in noisy patches and fine scratches to the
// weapon's plain texture, more of it the higher the wear, and what's left gets duller. Cloth (gloves) only gets dirty.
const WEAR = `
#ifdef USE_MAP
    float wa = wearNoise(vMapUv * 9.0) * 0.55 + wearNoise(vMapUv * 34.0) * 0.3 + wearNoise(vMapUv * vec2(260.0, 46.0)) * 0.15;
    float amount = pow(wearLevel, 0.7), edge = mix(0.86, 0.46, amount);
    float off = smoothstep(edge - 0.02, edge + 0.04, wa);
    vec3 below = wearCloth ? diffuseColor.rgb * 0.45 : texture2D(wearBare, vMapUv).rgb;
    diffuseColor.rgb = mix(diffuseColor.rgb * (1.0 - 0.3 * amount), below, off * (wearCloth ? 0.7 : 1.0));
#endif`;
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

export async function create(box, source, name, cloth) {
    const renderer = new THREE.WebGLRenderer({ alpha: true, antialias: true });
    renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
    renderer.toneMapping = THREE.NeutralToneMapping;   // Keeps a finish's colours as they are in its picture
    const scene = new THREE.Scene();
    const light = new THREE.PMREMGenerator(renderer);
    scene.environment = light.fromScene(new RoomEnvironment(), 0.04).texture;
    scene.environmentIntensity = 0.45;
    light.dispose();
    const sun = new THREE.DirectionalLight(0xffffff, 0.8);
    sun.position.set(2, 4, 5);
    scene.add(sun);
    const camera = new THREE.PerspectiveCamera(28, 1, 0.1, 1000);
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
        if (part.isMesh && !PLAIN.test(part.material.name)) parts.push({ mesh: part, bare: part.material });
    });
    const stand = new THREE.Group();
    stand.add(weapon);
    scene.add(stand);

    let width = 0, reach = 1, queued = false;
    function draw() {
        queued = false;
        if (controls.update()) queue();
        renderer.render(scene, camera);
    }
    function queue() {
        if (!queued) { queued = true; requestAnimationFrame(draw); }
    }
    controls.addEventListener("change", queue);

    // Centred, a little off side on and from above, filling the box
    function frame() {
        weapon.position.set(0, 0, 0);
        stand.rotation.set(0, 0, 0);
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
            skin.metalness = maps[1] ? 1 : 0;
            skin.onBeforeCompile = (shader) => {
                shader.uniforms.wearLevel = level;
                shader.uniforms.wearCloth = { value: cloth || !part.bare.map };
                shader.uniforms.wearBare = { value: part.bare.map };
                shader.fragmentShader = NOISE + shader.fragmentShader.replace("#include <map_fragment>", "#include <map_fragment>" + WEAR);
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
