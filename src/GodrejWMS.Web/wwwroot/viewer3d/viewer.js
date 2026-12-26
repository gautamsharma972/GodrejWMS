// Warehouse 3D viewer for Godrej WMS. One copy, used by the web page (/warehouse-3d, in a frame) and the mobile app (web view,
// served by the API at /viewer3d), so web and app always show the same model. Data: GET {apiBase}/api/warehouse-3d/{id}, the same
// layout and stock the Warehouse Heatmap uses. Read-only: nothing here changes stock.
import * as THREE from "./lib/three.module.min.js";

// ---------- Settings (metres). Gangway / aisle widths are defaults until the real building is measured. ----------
const CELL = 1.35;            // one location column (pallet 1.2 m + gap)
const ROW_DEPTH = { floor: 3.9, gangway: 3.5, aisle: 3.0, rack: 1.1, block: 6.0, edge: 0.6 };   // edge: a wall line with exit doors
const LEVEL_H = 1.75;         // rack level pitch
const PALLET_W = 1.2, PALLET_D = 1.0, PALLET_H = 0.15;
const LOAD_MAX_RACK = 1.35, LOAD_MAX_FLOOR = 1.5;
const TURN_SPEED = 1.6;      // radians per second when turning with the keys or the joystick
const EYE = 1.7, WALK_SPEED = 3.2, STAGING_W = 4.0, BODY_R = 0.3;
const FLOOR_TAG_MARGIN = 0.34;  // free floor at each end of a floor location, where its code is painted
const BEAM_H = 0.15, BEAM_TAG_RADIUS = 11, BEAM_TAG_MAX = 220;
const LABEL_RADIUS_WALK = 9, LABEL_RADIUS_OVERVIEW = 16, LABEL_MAX = 260;
const BAND_COLOURS = { "-1": 0xcbd5e1, 0: 0xffffff, 1: 0x16a34a, 2: 0x84cc16, 3: 0xfacc15, 4: 0xf97316, 5: 0xdc2626 };
const DIM = new THREE.Color(0xe5e7eb);

// ---------- Host configuration ----------
const params = new URLSearchParams(location.search);
const injected = window.__WMS3D || {};
const config = {
    host: injected.host || params.get("host") || "web",
    apiBase: injected.apiBase ?? "",
    token: injected.token || null,
    warehouseId: Number(params.get("warehouse")) || null,
    goto: params.get("goto") || null
};
const isTouch = matchMedia("(pointer: coarse)").matches;

function postToApp(message) {
    if (window.ReactNativeWebView) window.ReactNativeWebView.postMessage(JSON.stringify(message));
}

// ---------- DOM ----------
const $ = id => document.getElementById(id);
const canvas = $("scene");
const ui = {
    toolbar: $("toolbar"), name: $("wh-name"), asOf: $("as-of"), whWrap: $("wh-wrap"), whSel: $("sel-warehouse"),
    colours: $("sel-colours"), level: $("sel-level"), zoneWrap: $("zone-wrap"), zone: $("sel-zone"), typeWrap: $("type-wrap"), type: $("sel-type"),
    find: $("in-find"), findNav: $("find-nav"), findCount: $("find-count"), goto: $("in-goto"),
    liftPanel: $("lift-panel"), liftBadge: $("lift-badge"), liftLevels: $("lift-levels"),
    joystick: $("joystick"), knob: $("joy-knob"), hint: $("hint"), minimap: $("minimap"), legend: $("legend"),
    panel: $("panel"), panelBody: $("panel-body"), loading: $("loading"), loadingText: $("loading-text")
};

// ---------- Three.js basics ----------
const renderer = new THREE.WebGLRenderer({ canvas, antialias: !isTouch, powerPreference: "high-performance" });
renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, isTouch ? 1.5 : 2));
renderer.outputColorSpace = THREE.SRGBColorSpace;
const scene = new THREE.Scene();
scene.background = new THREE.Color(0xdfe7f0);
scene.fog = new THREE.Fog(0xdfe7f0, 90, 260);
const camera = new THREE.PerspectiveCamera(60, 1, 0.1, 600);
scene.add(new THREE.HemisphereLight(0xffffff, 0x8a93a3, 1.6));
const sun = new THREE.DirectionalLight(0xffffff, 1.4);
sun.position.set(-40, 80, -30);
scene.add(sun);
const world = new THREE.Group();
scene.add(world);

let needsRender = true;
const requestRender = () => { needsRender = true; };

// ---------- State ----------
let data = null;               // last model from the server
let layout = null;             // derived geometry: row z, bounds, obstacles
let locById = new Map();
let locByCode = new Map();
let blocks = [];               // carton blocks: {x,y,z,w,h,d, loc, item, mesh, index}
let slotMesh = null, slotLocs = [];
let beamTags = [];            // location codes on the rack beams: { x, y, z, back, parts }
let stripLabels = [];          // rack / floor area names, shown in Overview only (in Walk they would block the view)
let cartonMesh = null, reservedMesh = null;
let selected = null;
const outline = new THREE.LineSegments(new THREE.EdgesGeometry(new THREE.BoxGeometry(1, 1, 1)), new THREE.LineBasicMaterial({ color: 0x4f46e5 }));
outline.visible = false;
scene.add(outline);

// ---------- Reach truck with a man-up cage (Lift mode) ----------
// The operator rides in a blue mesh cage on the forks of a red reach truck; the mast extends as the cage goes up from the ground to
// level 6. Truck-local axes: -z points at the rack (the way the operator faces), +z is the truck body behind the mast.
const CAGE_EYE = 1.55;   // operator's eye above the cage floor
function meshTexture() {
    const c = document.createElement("canvas");
    c.width = c.height = 64;
    const g = c.getContext("2d");
    g.strokeStyle = "#1d4ed8"; g.lineWidth = 3;
    for (let i = 0; i <= 64; i += 16) { g.beginPath(); g.moveTo(i, 0); g.lineTo(i, 64); g.stroke(); g.beginPath(); g.moveTo(0, i); g.lineTo(64, i); g.stroke(); }
    const t = new THREE.CanvasTexture(c);
    t.colorSpace = THREE.SRGBColorSpace;
    t.wrapS = t.wrapT = THREE.RepeatWrapping;
    t.repeat.set(4, 4);
    return t;
}

function buildTruck() {
    const red = new THREE.MeshLambertMaterial({ color: 0xdc2626 });
    const grey = new THREE.MeshLambertMaterial({ color: 0x374151 });
    const black = new THREE.MeshLambertMaterial({ color: 0x111827 });
    const blue = new THREE.MeshLambertMaterial({ color: 0x2563eb });
    const box = (w, h, d, mat, x, y, z, parent) => { const m = new THREE.Mesh(new THREE.BoxGeometry(w, h, d), mat); m.position.set(x, y, z); parent.add(m); return m; };
    const truck = new THREE.Group();

    // Body and counterweight behind the mast, with the "A2P15S"-style red cover and grey bumper.
    box(1.0, 0.95, 0.75, red, 0, 0.58, 0.75, truck);
    box(1.04, 0.18, 0.8, grey, 0, 0.12, 0.75, truck);
    box(0.25, 0.5, 0.12, grey, 0.32, 0.4, 1.16, truck);
    // Straddle legs reaching under the cage, with red load wheels at the front.
    for (const x of [-0.5, 0.5]) {
        box(0.12, 0.12, 1.25, grey, x, 0.08, -0.45, truck);
        const wheel = new THREE.Mesh(new THREE.CylinderGeometry(0.09, 0.09, 0.08, 16), red);
        wheel.rotation.z = Math.PI / 2; wheel.position.set(x, 0.09, -1.0); truck.add(wheel);
    }
    for (const x of [-0.38, 0.38]) {
        const wheel = new THREE.Mesh(new THREE.CylinderGeometry(0.14, 0.14, 0.1, 16), black);
        wheel.rotation.z = Math.PI / 2; wheel.position.set(x, 0.14, 0.95); truck.add(wheel);
    }
    // Fixed outer mast; the inner mast and carriage move with the cage.
    const mastOuter = new THREE.Group(); truck.add(mastOuter);
    const outerL = box(0.09, 1, 0.12, grey, -0.36, 0, 0.25, mastOuter), outerR = box(0.09, 1, 0.12, grey, 0.36, 0, 0.25, mastOuter);
    const outerTop = box(0.82, 0.08, 0.12, grey, 0, 0, 0.25, mastOuter);
    const mastInner = new THREE.Group(); truck.add(mastInner);
    const innerL = box(0.07, 1, 0.1, black, -0.27, 0, 0.18, mastInner), innerR = box(0.07, 1, 0.1, black, 0.27, 0, 0.18, mastInner);
    const innerTop = box(0.62, 0.07, 0.1, black, 0, 0, 0.18, mastInner);

    // The cage on the forks: steel floor, blue frame, wire-mesh sides, open at the mast side.
    const cage = new THREE.Group(); truck.add(cage);
    box(0.08, 0.06, 1.05, grey, -0.25, 0.03, -0.45, cage); box(0.08, 0.06, 1.05, grey, 0.25, 0.03, -0.45, cage);   // forks
    box(1.1, 0.06, 1.0, blue, 0, 0.09, -0.5, cage);                                                                 // floor
    for (const [x, z] of [[-0.53, -0.98], [0.53, -0.98], [-0.53, -0.02], [0.53, -0.02]]) box(0.06, 1.1, 0.06, blue, x, 0.67, z, cage);
    box(1.12, 0.06, 0.06, blue, 0, 1.2, -0.98, cage); box(1.12, 0.06, 0.06, blue, 0, 0.62, -0.98, cage);           // front rails
    for (const x of [-0.53, 0.53]) { box(0.06, 0.06, 1.0, blue, x, 1.2, -0.5, cage); box(0.06, 0.06, 1.0, blue, x, 0.62, -0.5, cage); }
    box(1.12, 0.06, 0.06, blue, 0, 1.2, -0.02, cage);
    const wire = new THREE.MeshLambertMaterial({ map: meshTexture(), transparent: true, alphaTest: 0.3, side: THREE.DoubleSide, depthWrite: false });
    const panel = (w, h, x, y, z, ry) => { const m = new THREE.Mesh(new THREE.PlaneGeometry(w, h), wire); m.position.set(x, y, z); m.rotation.y = ry; cage.add(m); };
    panel(1.06, 1.05, 0, 0.65, -0.98, 0);
    panel(0.96, 1.05, -0.53, 0.65, -0.5, Math.PI / 2);
    panel(0.96, 1.05, 0.53, 0.65, -0.5, Math.PI / 2);
    // Operator's handle in the cage (the blue-and-grey tiller of the photo).
    box(0.05, 0.5, 0.05, grey, 0.35, 0.95, -0.15, cage);
    box(0.22, 0.06, 0.06, blue, 0.35, 1.22, -0.15, cage);

    truck.visible = false;
    scene.add(truck);
    return {
        group: truck,
        /** Puts the cage floor at <paramref name="cageY"/> metres and stretches the mast to suit. */
        setHeight(cageY) {
            cage.position.y = cageY;
            const outerH = Math.max(2.3, Math.min(cageY + 1.4, 6.5));
            for (const m of [outerL, outerR]) { m.scale.y = outerH; m.position.y = outerH / 2; }
            outerTop.position.y = outerH;
            const innerTop2 = cageY + 2.4;
            const innerH = Math.max(1.6, innerTop2 - Math.max(0, cageY - 0.2));
            for (const m of [innerL, innerR]) { m.scale.y = innerH; m.position.y = innerTop2 - innerH / 2; }
            innerTop.position.y = innerTop2;
            mastInner.visible = true;
        }
    };
}
const truck = buildTruck();

const state = {
    mode: "overview",
    colours: "natural",
    viewLevel: null,
    zone: "",
    type: "",
    find: "",
    findHits: [],
    findIndex: -1,
    liftLevel: 1,
    orbit: { target: new THREE.Vector3(), theta: -0.6, phi: 0.9, radius: 120 },
    walk: { x: 0, z: 0, y: EYE, targetY: EYE, yaw: 0, pitch: 0 },
    keys: new Set(),
    joy: { x: 0, y: 0 }
};

// ---------- Helpers ----------
const levelName = lv => (lv <= 1 ? "Ground" : `Level ${lv - 1}`) + ` (-${String(lv).padStart(2, "0")})`;
const fmt = n => Number(n).toLocaleString("en-IN", { maximumFractionDigits: 3 });
const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
function hash(n) { let h = Number(n) % 2147483647; h = (h * 16807) % 2147483647; return h / 2147483647; }

function cartonColour(item) {
    const t = hash(item.m);
    return new THREE.Color().setHSL(0.08 + t * 0.04, 0.42 + t * 0.2, 0.52 + (t - 0.5) * 0.16);
}

function cellX(cell) { return (cell - 1) * CELL + CELL / 2; }

// ---------- Material handling equipment parked in the charging area ----------
// 3D models of the machines a warehouse can list (its equipment comes with the warehouse's data, d.equipment: name n, model m):
// "reach" a HELI-style reach truck, "walkie" a black-and-red electric pallet truck, "rider" a stand-on rider pallet truck, "hand" a
// yellow manual hand pallet truck. Each stands in its own charging bay with a charger beside it and its name above it.

/** A flat painted name plate (e.g. HELI on the mast), facing -z. */
function namePlate(text, w, h, colour, bg) {
    const c = document.createElement("canvas"); c.width = 256; c.height = Math.round(256 * h / w);
    const x = c.getContext("2d");
    if (bg) { x.fillStyle = bg; x.fillRect(0, 0, c.width, c.height); }
    x.fillStyle = colour; x.font = `900 ${Math.round(c.height * 0.78)}px Arial, sans-serif`; x.textAlign = "center"; x.textBaseline = "middle";
    x.fillText(text, c.width / 2, c.height * 0.54);
    const t = new THREE.CanvasTexture(c); t.anisotropy = 4;
    const m = new THREE.Mesh(new THREE.PlaneGeometry(w, h), new THREE.MeshBasicMaterial({ map: t, transparent: !bg }));
    m.rotation.y = Math.PI;
    return m;
}

// ---- shape helpers for the machines (core three.js only: bevelled extrusions, lathes and tubes) ----
const eqMats = {};
function eqMat(colour, rough = 0.55, metal = 0.08, extra) {
    const k = `${colour}|${rough}|${metal}|${extra ? JSON.stringify(extra) : ""}`;
    return eqMats[k] || (eqMats[k] = new THREE.MeshStandardMaterial({ color: colour, roughness: rough, metalness: metal, ...extra }));
}
function roundedRectShape(w, h, r) {
    const s = new THREE.Shape(), x = -w / 2, y = -h / 2; r = Math.min(r, w / 2, h / 2);
    s.moveTo(x + r, y); s.lineTo(x + w - r, y); s.quadraticCurveTo(x + w, y, x + w, y + r); s.lineTo(x + w, y + h - r);
    s.quadraticCurveTo(x + w, y + h, x + w - r, y + h); s.lineTo(x + r, y + h); s.quadraticCurveTo(x, y + h, x, y + h - r);
    s.lineTo(x, y + r); s.quadraticCurveTo(x, y, x + r, y);
    return s;
}
/** A box with rounded corners and bevelled edges, centred on the origin. */
function roundedBoxGeo(w, h, d, r = 0.04) {
    const b = Math.min(r, w / 4, h / 4, d / 4);
    const g = new THREE.ExtrudeGeometry(roundedRectShape(w - 2 * b, h - 2 * b, r), { depth: Math.max(d - 2 * b, 0.001), bevelEnabled: true, bevelSize: b, bevelThickness: b, bevelSegments: 3, curveSegments: 6 });
    g.center(); return g;
}
/** A plan shape (in x/z, z towards the back) extruded up from y = 0 to h with bevelled edges. */
function planGeo(shape, h, bevel = 0.04) {
    const g = new THREE.ExtrudeGeometry(shape, { depth: Math.max(h - 2 * bevel, 0.001), bevelEnabled: true, bevelSize: bevel, bevelThickness: bevel, bevelSegments: 3, curveSegments: 18 });
    g.rotateX(Math.PI / 2);                     // shape y -> z, extrusion -> down
    g.translate(0, h - bevel, 0);
    return g;
}
/** A D-shaped plan: square front at zf, rounded back reaching zb, width w. */
function dPlan(w, zf, zb) {
    const r = w / 2, s = new THREE.Shape();
    s.moveTo(-r, zf); s.lineTo(r, zf); s.lineTo(r, zb - r); s.absarc(0, zb - r, r, 0, Math.PI, false); s.lineTo(-r, zf);
    return s;
}
/** A fork seen from the side (z/y), extruded across x: a heel rising at the back, a blade tapering to the tip. */
function forkGeo(len, thick, heel, width) {
    const s = new THREE.Shape();
    s.moveTo(0, 0); s.lineTo(-len + 0.12, 0); s.quadraticCurveTo(-len, 0, -len, thick * 0.35);
    s.lineTo(-len + 0.15, thick); s.lineTo(-0.06, thick); s.lineTo(-0.06, heel); s.lineTo(0, heel); s.lineTo(0, 0);
    const g = new THREE.ExtrudeGeometry(s, { depth: width, bevelEnabled: true, bevelSize: 0.008, bevelThickness: 0.008, bevelSegments: 1 });
    g.rotateY(-Math.PI / 2); g.translate(width / 2, 0, 0);     // shape x -> z, extrusion -> x
    return g;
}
function tubeGeo(points, r) {
    return new THREE.TubeGeometry(new THREE.CatmullRomCurve3(points.map(p => new THREE.Vector3(...p))), 24, r, 10, false);
}
/** A wheel: rounded tyre, a hub and a cap, axle along x. */
function wheelGroup(r, width, tyre, hub) {
    const g = new THREE.Group();
    const t = new THREE.Mesh(new THREE.CylinderGeometry(r, r, width * 0.8, 24), tyre); t.rotation.z = Math.PI / 2; g.add(t);
    for (const sx of [-1, 1]) {
        const rim = new THREE.Mesh(new THREE.TorusGeometry(r - width * 0.12, width * 0.12, 8, 24), tyre); rim.rotation.y = Math.PI / 2; rim.position.x = sx * width * 0.38; g.add(rim);
        const h = new THREE.Mesh(new THREE.CylinderGeometry(r * 0.55, r * 0.55, 0.01, 18), hub); h.rotation.z = Math.PI / 2; h.position.x = sx * width * 0.42; g.add(h);
        const c = new THREE.Mesh(new THREE.CylinderGeometry(r * 0.16, r * 0.16, 0.02, 10), eqMat(0x9ca3af, 0.35, 0.6)); c.rotation.z = Math.PI / 2; c.position.x = sx * width * 0.45; g.add(c);
    }
    return g;
}

/** One machine in its own axes: forks towards -z, body towards +z, standing on y = 0. */
function buildEquipment(kind) {
    const orange = eqMat(0xf26b1d, 0.45), amber = eqMat(0xf2a516, 0.45), grey = eqMat(0x6b7280, 0.5, 0.25), mastGrey = eqMat(0x3f4650, 0.5, 0.3),
          chrome = eqMat(0xdfe5ec, 0.22, 0.75), yellow = eqMat(0xf7c600, 0.45), red = eqMat(0xd61f26, 0.4), black = eqMat(0x16181d, 0.7),
          rubber = eqMat(0x1b1d22, 0.9), poly = eqMat(0xf3f4f6, 0.6), redHub = eqMat(0xb91c1c, 0.5), darkPlastic = eqMat(0x2a2f37, 0.6),
          amberLamp = eqMat(0xffa21a, 0.3, 0, { emissive: 0xff7a00, emissiveIntensity: 0.7 });
    const g = new THREE.Group();
    const put = (geo, m, x = 0, y = 0, z = 0) => { const o = new THREE.Mesh(geo, m); o.position.set(x, y, z); g.add(o); return o; };
    const rbox = (w, h, d, r, m, x, y, z) => put(roundedBoxGeo(w, h, d, r), m, x, y, z);
    const cyl = (r, h, m, x, y, z, seg = 18) => put(new THREE.CylinderGeometry(r, r, h, seg), m, x, y, z);
    const wheel = (r, wd, tyre, hub, x, z) => { const w = wheelGroup(r, wd, tyre, hub); w.position.set(x, r, z); g.add(w); return w; };
    /** A swivel castor: bracket plate, fork arms and a small wheel. */
    const castor = (r, x, z, top) => {
        cyl(0.05, 0.02, mastGrey, x, top, z, 12);
        for (const sx of [-1, 1]) rbox(0.012, top - r, 0.05, 0.004, mastGrey, x + sx * 0.04, r + (top - r) / 2, z);
        wheel(r, 0.05, rubber, grey, x, z);
    };
    const plate = (text, w, h, colour, bg, x, y, z, ry = 0) => { const p = namePlate(text, w, h, colour, bg); p.position.set(x, y, z); p.rotation.y += ry; g.add(p); return p; };
    /** Two tapered forks from the carriage face at z0, with load rollers under the tips if wanted. */
    const forks = (m, len, z0, y0, heel, rollers) => {
        for (const x of [-0.28, 0.28]) {
            put(forkGeo(len, 0.055, heel, 0.15), m, x, y0, z0);
            if (rollers) for (const dz of [0.1, 0.24]) wheel(0.035, 0.07, poly, poly, x, z0 - len + dz);
        }
    };
    /** A tiller: a curved arm from the pivot and a head with two grips and thumb buttons. */
    const tiller = (armM, headM, pivot, top) => {
        cyl(0.06, 0.08, black, pivot[0], pivot[1], pivot[2]);
        put(tubeGeo([pivot, [0, (pivot[1] + top[1]) / 2, (pivot[2] + top[2]) / 2 + 0.03], top], 0.032), armM);
        rbox(0.2, 0.09, 0.14, 0.04, headM, top[0], top[1] + 0.03, top[2]);
        for (const sx of [-1, 1]) {
            const grip = put(new THREE.TorusGeometry(0.07, 0.02, 8, 16, Math.PI), black, sx * 0.14, top[1] + 0.03, top[2]);
            grip.rotation.set(Math.PI / 2, 0, sx > 0 ? -Math.PI / 2 : Math.PI / 2);
            cyl(0.018, 0.03, red, sx * 0.06, top[1] + 0.085, top[2] - 0.02, 10);
        }
    };
    if (kind === "reach") {
        // HELI reach truck: orange body with a rounded back on a black base, side-seated cab, curved overhead guard,
        // dark-grey mast with rails, chains and cylinders, outrigger legs with load wheels, forks low between them
        put(planGeo(dPlan(1.12, 0.32, 1.98), 0.22, 0.03), black, 0, 0.02, 0);
        put(planGeo(dPlan(1.08, 0.36, 1.94), 0.86, 0.06), orange, 0, 0.24, 0);
        put(planGeo(dPlan(0.98, 1.08, 1.86), 0.05, 0.02), darkPlastic, 0, 1.1, 0);              // battery cover top
        for (let i = 0; i < 5; i++) rbox(0.02, 0.32, 0.05, 0.008, darkPlastic, -0.56, 0.62, 1.15 + i * 0.1);   // side vents
        plate("HELI", 0.5, 0.16, "#ffffff", null, 0.553, 0.78, 1.2, -Math.PI / 2);
        plate("HELI", 0.5, 0.16, "#ffffff", null, -0.553, 0.78, 1.2, Math.PI / 2);
        plate("Li-ion 20 G2", 0.38, 0.06, "#1f2937", null, 0.553, 0.6, 1.2, -Math.PI / 2);
        // cab: low front cowl, black seat facing sideways with a high back, a small steering wheel and console
        rbox(1.04, 0.55, 0.3, 0.06, orange, 0, 0.55, 0.47);
        rbox(0.42, 0.1, 0.44, 0.04, black, 0.1, 1.22, 0.78);
        rbox(0.09, 0.5, 0.46, 0.04, black, 0.4, 1.5, 0.78);
        rbox(0.32, 0.22, 0.2, 0.04, darkPlastic, -0.3, 1.0, 0.48);
        const sw = put(new THREE.TorusGeometry(0.12, 0.015, 8, 20), black, -0.3, 1.18, 0.52); sw.rotation.x = -1.1;
        // overhead guard: four round posts, a curved orange roof with slats, an amber beacon
        for (const [x, z] of [[-0.5, 0.2], [0.5, 0.2], [-0.5, 1.28], [0.5, 1.28]]) cyl(0.03, 1.25, mastGrey, x, 1.75, z, 10);
        const R = 1.5, roofM = eqMat(0xf26b1d, 0.45, 0.08, { side: THREE.DoubleSide });
        const roof = put(new THREE.CylinderGeometry(R, R, 1.1, 24, 1, true, Math.PI / 2 - 0.4, 0.8), roofM, 0, 2.42 - R, 0.74);
        roof.rotation.z = Math.PI / 2;
        for (let i = -2; i <= 2; i++) { const a = i * 0.14, slat = put(new THREE.BoxGeometry(1.1, 0.03, 0.04), mastGrey, 0, 2.42 - R + R * Math.cos(a) + 0.01, 0.74 + R * Math.sin(a)); slat.rotation.x = -a; }
        cyl(0.05, 0.05, black, 0.35, 2.44, 1.1, 12); put(new THREE.SphereGeometry(0.06, 14, 10, 0, Math.PI * 2, 0, Math.PI / 2), amberLamp, 0.35, 2.46, 1.1);
        // mast: outer and inner rails, cross ties, twin lift cylinders, a free-lift cylinder, chains
        for (const x of [-0.46, 0.46]) { rbox(0.1, 4.15, 0.16, 0.015, mastGrey, x, 2.1, -0.02); rbox(0.07, 4.0, 0.1, 0.012, grey, x * 0.84, 2.1, -0.1); }
        for (const y of [0.25, 2.2, 4.12]) rbox(1.0, 0.12, 0.1, 0.02, mastGrey, 0, y, 0.04);
        for (const x of [-0.22, 0.22]) { cyl(0.05, 3.3, chrome, x, 1.85, 0.06, 14); cyl(0.065, 1.4, mastGrey, x, 0.95, 0.06, 14); }
        cyl(0.06, 1.0, chrome, 0, 1.1, -0.06, 14);
        for (const x of [-0.12, 0.12]) for (let i = 0; i < 26; i++) rbox(0.035, 0.07, 0.012, 0.005, i % 2 ? black : darkPlastic, x, 0.75 + i * 0.075, -0.15);
        plate("HELI", 0.62, 0.2, "#ffffff", "#e5590f", 0, 3.75, -0.12);
        // outrigger legs, rounded at the front, each with a pair of red-hubbed load wheels
        for (const x of [-0.52, 0.52]) {
            rbox(0.16, 0.2, 1.7, 0.05, mastGrey, x, 0.12, -0.5);
            rbox(0.17, 0.06, 1.6, 0.02, orange, x, 0.25, -0.45);
            for (const dz of [-1.12, -0.92]) wheel(0.09, 0.12, poly, redHub, x, dz);
        }
        // carriage with a load backrest, the forks low between the legs
        rbox(0.86, 0.12, 0.08, 0.02, mastGrey, 0, 0.2, -0.24); rbox(0.86, 0.12, 0.08, 0.02, mastGrey, 0, 0.6, -0.24);
        for (let i = 0; i < 6; i++) rbox(0.03, 0.75, 0.03, 0.008, mastGrey, -0.375 + i * 0.15, 0.95, -0.25);
        rbox(0.86, 0.05, 0.05, 0.015, mastGrey, 0, 1.32, -0.25);
        forks(mastGrey, 1.1, -0.29, 0.14, 0.55, false);
        wheel(0.22, 0.2, rubber, grey, 0.22, 1.35); castor(0.08, -0.32, 1.55, 0.2);
    } else if (kind === "walkie") {
        // modern electric pallet truck, black and red: black drive-wheel housing and body, red top cover over the motor, a round
        // blue-and-white badge low on the front, black frame plate, long flat dark forks with rollers, a tall black tiller with
        // a red middle section and a closed black loop handle with a red head piece
        const forkDark = eqMat(0x2b2f36, 0.55, 0.2);
        put(planGeo(dPlan(0.8, 0.12, 0.84), 0.34, 0.04), black, 0, 0.02, 0);
        put(planGeo(dPlan(0.74, 0.14, 0.8), 0.4, 0.05), black, 0, 0.36, 0);
        put(planGeo(dPlan(0.74, 0.14, 0.8), 0.1, 0.035), red, 0, 0.75, 0);
        for (const sx of [-1, 1]) rbox(0.012, 0.05, 0.5, 0.006, red, sx * 0.375, 0.7, 0.44);       // red trim lines on the sides
        const bc = document.createElement("canvas"); bc.width = bc.height = 128; const bx = bc.getContext("2d");
        bx.fillStyle = "#ffffff"; bx.beginPath(); bx.arc(64, 64, 62, 0, Math.PI * 2); bx.fill();
        bx.fillStyle = "#1d4ed8"; bx.beginPath(); bx.arc(64, 64, 50, 0, Math.PI * 2); bx.fill();
        bx.fillStyle = "#ffffff"; bx.beginPath(); bx.arc(64, 64, 20, 0, Math.PI * 2); bx.fill();
        put(new THREE.CircleGeometry(0.06, 24), new THREE.MeshBasicMaterial({ map: new THREE.CanvasTexture(bc) }), 0, 0.2, 0.892);
        rbox(0.68, 0.62, 0.08, 0.03, black, 0, 0.35, 0.06);
        forks(forkDark, 1.15, 0.02, 0.0, 0.3, true);
        // tiller: black lower part, red middle, black upper part, closed loop handle with a red head on top
        const pv = [0, 0.86, 0.5], tp = [0, 1.3, 0.8], at = f => pv.map((v, i) => v + (tp[i] - v) * f);
        cyl(0.07, 0.08, black, ...pv);
        put(tubeGeo([at(0), at(0.18), at(0.36)], 0.035), black);
        put(tubeGeo([at(0.36), at(0.5), at(0.66)], 0.04), red);
        put(tubeGeo([at(0.66), at(0.82), at(1)], 0.035), black);
        const loop = put(new THREE.TorusGeometry(0.15, 0.028, 10, 28), black, 0, tp[1] + 0.12, tp[2] + 0.06); loop.rotation.x = -0.55;
        rbox(0.2, 0.08, 0.12, 0.035, red, 0, tp[1] + 0.02, tp[2] - 0.0);
        rbox(0.12, 0.04, 0.08, 0.02, red, 0, tp[1] + 0.26, tp[2] + 0.13);
        wheel(0.13, 0.11, rubber, grey, 0, 0.52); castor(0.06, -0.31, 0.62, 0.2); castor(0.06, 0.31, 0.62, 0.2);
    } else if (kind === "rider") {
        // stand-on rider: orange-yellow battery body on a black base, black top with a red emergency stop, short black tiller,
        // a ridged black fold-down platform at the back near the floor, long tapered black forks with rollers
        rbox(0.86, 0.2, 0.74, 0.05, black, 0, 0.12, 0.42);
        rbox(0.82, 0.86, 0.7, 0.07, amber, 0, 0.64, 0.42);
        rbox(0.8, 0.06, 0.68, 0.03, black, 0, 1.09, 0.42);
        for (let i = 0; i < 4; i++) rbox(0.015, 0.4, 0.04, 0.006, eqMat(0xc77d0c, 0.5), 0.415, 0.6, 0.25 + i * 0.1);
        cyl(0.03, 0.05, black, 0.25, 1.14, 0.56, 12); put(new THREE.SphereGeometry(0.055, 16, 10, 0, Math.PI * 2, 0, Math.PI / 2), red, 0.25, 1.16, 0.56);
        tiller(black, black, [0, 1.12, 0.62], [0, 1.4, 0.78]);
        rbox(0.72, 0.55, 0.08, 0.03, black, 0, 0.36, 0.04);
        // fold-down platform on two hinge brackets, ridged on top
        for (const x of [-0.3, 0.3]) rbox(0.05, 0.16, 0.08, 0.015, black, x, 0.14, 0.8);
        rbox(0.74, 0.05, 0.56, 0.02, black, 0, 0.09, 1.08);
        for (let i = 0; i < 7; i++) rbox(0.66, 0.02, 0.025, 0.008, darkPlastic, 0, 0.125, 0.84 + i * 0.08);
        forks(black, 1.2, 0.0, 0.0, 0.32, true);
        wheel(0.13, 0.12, rubber, grey, 0, 0.56); castor(0.06, -0.33, 0.66, 0.18); castor(0.06, 0.33, 0.66, 0.18);
    } else {
        // manual hand pallet truck: all yellow, pump with a chrome ram, long black handle with a loop grip, white wheels
        rbox(0.68, 0.3, 0.07, 0.025, yellow, 0, 0.2, 0.04);
        forks(yellow, 1.15, 0.0, 0.0, 0.26, true);
        cyl(0.065, 0.26, yellow, 0, 0.3, 0.18, 16); cyl(0.03, 0.14, chrome, 0, 0.5, 0.18, 12); rbox(0.14, 0.05, 0.1, 0.02, yellow, 0, 0.17, 0.18);
        put(tubeGeo([[0, 0.55, 0.2], [0, 0.95, 0.33], [0, 1.3, 0.45]], 0.022), black);
        const grip = put(new THREE.TorusGeometry(0.12, 0.022, 10, 22), black, 0, 1.42, 0.49); grip.rotation.x = 0.35;
        rbox(0.06, 0.02, 0.1, 0.008, red, 0, 1.31, 0.42);
        wheel(0.09, 0.07, poly, yellow, -0.07, 0.2); wheel(0.09, 0.07, poly, yellow, 0.07, 0.2);
    }
    g.traverse(o => { if (o.isMesh) o.castShadow = true; });
    return g;
}

/** Machines shown by the site's own photo (cut out, img/): an upright cut-out at real height that always turns to the viewer, so the
 *  machine looks exactly like the photo. Height in metres; the box is the floor it takes (x across, z along the bay) for walking. */
const EQUIPMENT_PHOTOS = {
    reach: { src: "img/reach-truck.png", h: 3.2, box: [1.3, 2.6] },
    walkie: { src: "img/electric-pallet-truck.png", h: 1.35, box: [0.8, 1.8] },
};
const photoLoader = new THREE.TextureLoader();
function equipmentPhoto(kind, onFail) {
    const p = EQUIPMENT_PHOTOS[kind];
    const mat = new THREE.SpriteMaterial({ transparent: true, alphaTest: 0.08 });
    const sprite = new THREE.Sprite(mat);
    sprite.center.set(0.5, 0);                   // stands on the floor
    sprite.scale.set(p.h * 0.7, p.h, 1);
    photoLoader.load(`${p.src}?v=19`, tex => {
        tex.colorSpace = THREE.SRGBColorSpace;
        mat.map = tex; mat.needsUpdate = true;
        sprite.scale.set(p.h * tex.image.width / tex.image.height, p.h, 1);
        requestRender();
    }, undefined, onFail);
    return sprite;
}

/** Parks the equipment in the charging area in one row along its west side, the Men Canteen wall, each machine parallel to that wall
 *  (forks to the north) in its own bay, its charger on the wall beside it. */
const equipmentSpots = [];
function parkEquipment(x0, z0, w, dep, list) {
    if (!list.length) return;
    const bay = dep / list.length;
    const lineMat = new THREE.MeshBasicMaterial({ color: 0xffffff });
    const chargerMat = new THREE.MeshLambertMaterial({ color: 0x334155 }), lampMat = new THREE.MeshBasicMaterial({ color: 0x22c55e });
    const cx = x0 + 1.55;   // machine centre line, 1.55 m off the wall
    list.forEach((eq, i) => {
        const cz = z0 + (i + 0.5) * bay;
        if (i > 0) {
            const line = new THREE.Mesh(new THREE.PlaneGeometry(3.2, 0.08), lineMat);
            line.rotation.x = -Math.PI / 2; line.position.set(x0 + 1.7, 0.025, z0 + i * bay); world.add(line);
        }
        const photo = EQUIPMENT_PHOTOS[eq.kind];
        let m;
        if (photo) {
            m = equipmentPhoto(eq.kind, () => {   // photo missing: fall back to the built model
                world.remove(m); const b = buildEquipment(eq.kind); b.position.set(cx, 0, cz + 0.2); world.add(b); requestRender();
            });
            m.position.set(cx, 0, cz + 0.2);
            // a soft dark shadow on the floor under the photo (the photo's own white floor is cut away)
            const shadow = new THREE.Mesh(new THREE.CircleGeometry(1, 32), new THREE.MeshBasicMaterial({ color: 0x000000, transparent: true, opacity: 0.22, depthWrite: false }));
            shadow.rotation.x = -Math.PI / 2; shadow.scale.set(photo.box[0] * 0.42, photo.box[1] * 0.3, 1); shadow.position.set(cx, 0.03, cz + 0.2); world.add(shadow);
        } else {
            m = buildEquipment(eq.kind);   // forks towards -z: the north, parallel to the wall
            m.position.set(cx, 0, cz + 0.2);
        }
        world.add(m);
        const charger = new THREE.Mesh(new THREE.BoxGeometry(0.35, 1.3, 0.6), chargerMat);
        charger.position.set(x0 + 0.3, 0.65, cz + 0.9); world.add(charger);
        const lamp = new THREE.Mesh(new THREE.BoxGeometry(0.04, 0.12, 0.3), lampMat);
        lamp.position.set(x0 + 0.49, 1.1, cz + 0.9); world.add(lamp);
        const tag = textSprite(eq.name, { size: 40, colour: "#7c2d12", bg: "rgba(255,247,237,.94)", scale: 0.45 });
        tag.position.set(cx, eq.kind === "reach" ? 4.5 : 2.2, cz); world.add(tag);
        if (photo) equipmentSpots.push({ x0: cx - photo.box[0] / 2, x1: cx + photo.box[0] / 2, z0: cz + 0.2 - photo.box[1] / 2, z1: cz + 0.2 + photo.box[1] / 2 });
        else { const bb = new THREE.Box3().setFromObject(m); equipmentSpots.push({ x0: bb.min.x, x1: bb.max.x, z0: bb.min.z, z1: bb.max.z }); }
    });
}

// ---------- Textures ----------
function cardboardTexture() {
    const c = document.createElement("canvas");
    c.width = c.height = 128;
    const g = c.getContext("2d");
    g.fillStyle = "#ffffff"; g.fillRect(0, 0, 128, 128);
    g.strokeStyle = "rgba(90,60,20,.45)"; g.lineWidth = 2;
    for (const p of [0, 64]) { g.strokeRect(p + 1, 1, 62, 62); g.strokeRect(p + 1, 65, 62, 62); }
    g.fillStyle = "rgba(120,80,30,.18)"; g.fillRect(28, 0, 8, 128); g.fillRect(92, 0, 8, 128);
    const t = new THREE.CanvasTexture(c);
    t.colorSpace = THREE.SRGBColorSpace;
    t.wrapS = t.wrapT = THREE.RepeatWrapping;
    return t;
}

function textSprite(text, { size = 48, colour = "#0f172a", bg = "rgba(255,255,255,.88)", scale = 1 } = {}) {
    const c = document.createElement("canvas");
    const g = c.getContext("2d");
    g.font = `800 ${size}px system-ui, sans-serif`;
    const w = Math.ceil(g.measureText(text).width) + size;
    c.width = w; c.height = Math.ceil(size * 1.5);
    g.font = `800 ${size}px system-ui, sans-serif`;
    g.fillStyle = bg; g.beginPath(); g.roundRect(0, 0, c.width, c.height, size * 0.3); g.fill();
    g.fillStyle = colour; g.textBaseline = "middle"; g.fillText(text, size / 2, c.height / 2);
    const tex = new THREE.CanvasTexture(c);
    tex.colorSpace = THREE.SRGBColorSpace;
    const sprite = new THREE.Sprite(new THREE.SpriteMaterial({ map: tex, depthWrite: false }));
    const h = 1.0 * scale;
    sprite.scale.set(h * c.width / c.height, h, 1);
    return sprite;
}

// Carton labels: one canvas per material + PKM, cached.
const labelCache = new Map();
function labelTexture(item) {
    const key = `${item.m}|${item.p}|${item.k}|${item.b}`;
    let tex = labelCache.get(key);
    if (tex) return tex;
    const c = document.createElement("canvas");
    c.width = 256; c.height = 160;
    const g = c.getContext("2d");
    g.fillStyle = item.k === "R" ? "#dbeafe" : item.k === "W" ? "#ffedd5" : "#ffffff";
    g.fillRect(0, 0, 256, 160);
    g.strokeStyle = "#1e293b"; g.lineWidth = 4; g.strokeRect(2, 2, 252, 156);
    g.fillStyle = "#0f172a"; g.textBaseline = "top";
    g.font = "800 42px system-ui, sans-serif"; g.fillText(String(item.m), 12, 8, 232);
    g.font = "600 21px system-ui, sans-serif";
    const words = String(item.d || "").split(/\s+/).filter(Boolean);
    const lines = []; let line = "";
    for (const w of words) {
        const test = line ? line + " " + w : w;
        if (g.measureText(test).width > 232 && line) { lines.push(line); line = w; if (lines.length === 2) break; } else line = test;
    }
    if (lines.length < 2 && line) lines.push(line);
    lines.slice(0, 2).forEach((l, i) => g.fillText(l, 12, 58 + i * 25, 232));
    // PKM on the left, the boxes of this material + PKM in the location on the right.
    const qty = Number(item.b || 0).toLocaleString("en-IN", { maximumFractionDigits: 3 }) + " box";
    g.font = "800 26px system-ui, sans-serif";
    const qw = Math.min(g.measureText(qty).width, 110);
    g.fillStyle = "#0f172a"; g.textAlign = "right"; g.fillText(qty, 244, 120, 110); g.textAlign = "left";
    g.fillStyle = "#3730a3";
    g.fillText("PKM " + item.p + (item.k === "R" ? " · GIT-IN" : item.k === "W" ? " · GIT-OUT" : ""), 12, 120, 232 - qw - 12);
    tex = new THREE.CanvasTexture(c);
    tex.colorSpace = THREE.SRGBColorSpace;
    tex.anisotropy = 4;
    labelCache.set(key, tex);
    if (labelCache.size > 800) { const first = labelCache.keys().next().value; labelCache.get(first).dispose(); labelCache.delete(first); }
    return tex;
}

// ---------- Build the scene from the model ----------
function clearWorld() {
    world.traverse(o => {
        if (o.geometry) o.geometry.dispose();
        if (o.material) (Array.isArray(o.material) ? o.material : [o.material]).forEach(m => { m.map?.dispose(); m.dispose(); });
    });
    world.clear();
    labelPool.forEach(l => { l.mesh.visible = false; });
    beamPool.forEach(l => { l.mesh.visible = false; });
    blocks = []; slotLocs = []; stripLabels = []; beamTags = []; selected = null; outline.visible = false; equipmentSpots.length = 0;
}

/** The column runs of a rack strip that really hold locations: a strip crossing the cross gangway (after column 27) is two runs,
 *  so no steel is drawn over the gangway and people can walk through it. */
function stripRuns(d, s) {
    if (s.f) {
        // A floor area is open at the cross gangway only when none of its locations stands in it (F01; not F02, F03 ...).
        const ga = d.gangwayAfter, gc = d.gangwayCells;
        const crossed = ga > 0 && s.x0 <= ga && s.x1 > ga + gc
            && !d.locations.some(l => l.f && l.rk === s.id && l.x >= ga + 0.5 && l.x <= ga + gc + 0.5);
        return crossed ? [[s.x0, ga], [ga + gc + 1, s.x1]] : [[s.x0, s.x1]];
    }
    if (!d._cols) {
        d._cols = new Set();
        for (const l of d.locations) if (!l.f) d._cols.add(l.r + "|" + l.x);
    }
    const runs = []; let start = null;
    for (let c = s.x0; c <= s.x1 + 1; c++) {
        const used = c <= s.x1 && d._cols.has(s.r + "|" + c);
        if (used && start === null) start = c;
        if (!used && start !== null) { runs.push([start, c - 1]); start = null; }
    }
    return runs.length ? runs : [[s.x0, s.x1]];
}

function computeLayout(d) {
    const z0 = []; let z = 0;
    d.rows.forEach((r, i) => { z0[i] = z; z += ROW_DEPTH[r.k] ?? 3; });
    const width = d.cells * CELL;
    const obstacles = [];
    for (const s of d.strips) {
        const depth = ROW_DEPTH[s.f ? "floor" : "rack"];
        for (const [a, b] of stripRuns(d, s)) obstacles.push({ x0: (a - 1) * CELL, x1: b * CELL, z0: z0[s.r], z1: z0[s.r] + depth });
    }
    for (const b of d.blocks) {
        // A cage that holds storage is open: only its cage rows stand in the way, so people walk the gangways between them.
        if (b.h) continue;
        if (["Office", "Cage", "Canteen", "Washroom"].includes(b.k)) obstacles.push({ x0: (b.x - 1) * CELL, x1: (b.x - 1 + b.w) * CELL, z0: z0[b.r], z1: z0[b.r] + rowsDepth(d, z0, b.r, b.rs) });
    }
    for (const l of d.locations) {
        if (l.zf == null) continue;
        const span = rowsDepth(d, z0, l.r, l.rs), w = (l.wd ?? 1) * CELL, x = cellX(l.x);
        obstacles.push({ x0: x - w / 2, x1: x + w / 2, z0: z0[l.r] + l.zf * span, z1: z0[l.r] + (l.zf + l.df) * span });
    }
    return { z0, length: z, width, obstacles, bounds: { x0: -STAGING_W, x1: width + STAGING_W, z0: 0, z1: z } };
}

function rowsDepth(d, z0, r, span) {
    const last = Math.min(d.rows.length - 1, r + span - 1);
    return z0[last] + (ROW_DEPTH[d.rows[last].k] ?? 3) - z0[r];
}

function rowZ(r) { return layout.z0[r]; }
function rowD(r) { return ROW_DEPTH[data.rows[r].k] ?? 3; }
/** North edge and depth of a location: its row's, or for a location inside a block (an aerosol cage row) its share of the block. */
function locZ(loc) { return loc.zf == null ? rowZ(loc.r) : rowZ(loc.r) + loc.zf * rowsDepth(data, layout.z0, loc.r, loc.rs); }
function locD(loc) { return loc.zf == null ? rowD(loc.r) : loc.df * rowsDepth(data, layout.z0, loc.r, loc.rs); }

function buildScene(d) {
    clearWorld();
    data = d;
    layout = computeLayout(d);
    locById = new Map(d.locations.map(l => [l.id, l]));
    locByCode = new Map(d.locations.map(l => [l.c.toUpperCase(), l]));
    const { width, length } = layout;

    // Floor, staging strips, gangways and aisles.
    const floor = new THREE.Mesh(new THREE.PlaneGeometry(width + STAGING_W * 2 + 20, length + 20), new THREE.MeshLambertMaterial({ color: 0xc9ced6 }));
    floor.rotation.x = -Math.PI / 2; floor.position.set(width / 2, 0, length / 2);
    world.add(floor);
    // The west strip ends where F01 ends (the main gangway south of it starts the south end, whose rooms reach into the strip's width).
    const firstEdge = d.rows.findIndex(r => r.k === "edge");
    const westEnd = firstEdge > 0 ? layout.z0[firstEdge - 1] : length;
    for (const [x, len, label] of [[-STAGING_W / 2, westEnd, "Staging · loading / unloading"], [width + STAGING_W / 2, length, "Staging · loading / unloading"]]) {
        const strip = new THREE.Mesh(new THREE.PlaneGeometry(STAGING_W, len), new THREE.MeshLambertMaterial({ color: 0xbfdbfe }));
        strip.rotation.x = -Math.PI / 2; strip.position.set(x, 0.01, len / 2);
        world.add(strip);
        // The west strip's label in its northern part, clear of blocks drawn over the strip further south (the exit beside F02).
        const s = textSprite(label, { size: 40, scale: 1.4 }); s.position.set(x, 1.2, x < 0 ? len * 0.3 : len / 2); world.add(s);
    }
    d.rows.forEach((r, i) => {
        if (r.k !== "gangway" && r.k !== "aisle") return;
        const m = new THREE.Mesh(new THREE.PlaneGeometry(width, rowD(i)), new THREE.MeshLambertMaterial({ color: r.k === "gangway" ? 0x9aa3af : 0xb4bbc5 }));
        m.rotation.x = -Math.PI / 2; m.position.set(width / 2, 0.015, rowZ(i) + rowD(i) / 2);
        world.add(m);
        const line = new THREE.Mesh(new THREE.PlaneGeometry(width, 0.12), new THREE.MeshBasicMaterial({ color: 0xfacc15 }));
        line.rotation.x = -Math.PI / 2; line.position.set(width / 2, 0.02, rowZ(i) + rowD(i) / 2);
        world.add(line);
    });

    // The cross gangway (north to south, after column 27): grey floor with a yellow centre line, free to walk through.
    // Painted row by row, skipping rows where something stands in it (floor areas other than F01, blocks such as the office).
    if (d.gangwayAfter > 0 && d.gangwayCells > 0) {
        const ga = d.gangwayAfter, gc = d.gangwayCells;
        const gx = ga * CELL + gc * CELL / 2, gw = gc * CELL;
        const busy = new Set();
        for (const l of d.locations) if (l.f && l.x >= ga + 0.5 && l.x <= ga + gc + 0.5) busy.add(l.r);
        for (const b of d.blocks) {
            if (b.k === "Gangway" || b.x > ga + gc || b.x + b.w - 1 <= ga) continue;
            for (let r = b.r; r < b.r + b.rs; r++) busy.add(r);
        }
        const greyMat = new THREE.MeshLambertMaterial({ color: 0x9aa3af }), lineMat = new THREE.MeshBasicMaterial({ color: 0xfacc15 });
        d.rows.forEach((r, i) => {
            if (busy.has(i)) return;
            const m = new THREE.Mesh(new THREE.PlaneGeometry(gw, rowD(i)), greyMat);
            m.rotation.x = -Math.PI / 2; m.position.set(gx, 0.017, rowZ(i) + rowD(i) / 2);
            world.add(m);
            const line = new THREE.Mesh(new THREE.PlaneGeometry(0.12, rowD(i)), lineMat);
            line.rotation.x = -Math.PI / 2; line.position.set(gx, 0.022, rowZ(i) + rowD(i) / 2);
            world.add(line);
        });
    }

    // Non-storage blocks.
    let parked = false;
    for (const b of d.blocks) {
        const x0 = (b.x - 1) * CELL, w = b.w * CELL, z = rowZ(b.r), dep = rowsDepth(d, layout.z0, b.r, b.rs);
        const cx = x0 + w / 2, cz = z + dep / 2;
        if (b.k === "Gangway") {
            const m = new THREE.Mesh(new THREE.PlaneGeometry(w, dep), new THREE.MeshLambertMaterial({ color: 0x9aa3af }));
            m.rotation.x = -Math.PI / 2; m.position.set(cx, 0.016, cz); world.add(m);
            continue;
        }
        if (b.k === "Office") {
            const m = new THREE.Mesh(new THREE.BoxGeometry(w, 4.2, dep), new THREE.MeshLambertMaterial({ color: 0xe2e8f0 }));
            m.position.set(cx, 2.1, cz); world.add(m);
            const roof = new THREE.Mesh(new THREE.BoxGeometry(w + 0.3, 0.2, dep + 0.3), new THREE.MeshLambertMaterial({ color: 0x64748b }));
            roof.position.set(cx, 4.3, cz); world.add(roof);
        } else if (b.k === "Canteen" || b.k === "Washroom") {
            // Rooms south of F01: low walls, no roof, so the room reads from above.
            const m = new THREE.Mesh(new THREE.BoxGeometry(w - 0.1, 3.0, dep - 0.1), new THREE.MeshLambertMaterial({ color: b.k === "Canteen" ? 0xfecdd3 : 0xbae6fd }));
            m.position.set(cx, 1.5, cz); world.add(m);
        } else if (b.k === "StripLabel") {
            // A label written on the west staging strip beside the rack rows it names.
            const s = textSprite(b.l, { size: 40, scale: 1.4 }); s.position.set(cx, 1.2, cz); world.add(s);
            continue;
        } else if (b.k === "Exit" && b.x + b.w <= 1.001) {
            // An emergency exit in the west wall, at the loading bay: the door in the wall facing east, a green walkway across the strip.
            const walk = new THREE.Mesh(new THREE.PlaneGeometry(w, Math.min(dep, 2.4)), new THREE.MeshLambertMaterial({ color: 0x22c55e, transparent: true, opacity: 0.55 }));
            walk.rotation.x = -Math.PI / 2; walk.position.set(cx, 0.03, cz); world.add(walk);
            const door = new THREE.Mesh(new THREE.BoxGeometry(0.18, 2.3, 2.2), new THREE.MeshLambertMaterial({ color: 0x16a34a }));
            door.position.set(x0 + 0.09, 1.15, cz); world.add(door);
            const s = textSprite("EMERGENCY EXIT", { size: 40, colour: "#ffffff", bg: "#15803d", scale: 0.9 }); s.position.set(x0 + 0.6, 4.4, cz); world.add(s);
            continue;
        } else if (b.k === "Exit") {
            // An emergency exit door in the wall line, with its green sign.
            const door = new THREE.Mesh(new THREE.BoxGeometry(Math.min(w, 2.2), 2.3, 0.18), new THREE.MeshLambertMaterial({ color: 0x16a34a }));
            door.position.set(cx, 1.15, cz); world.add(door);
            const s = textSprite("EMERGENCY EXIT", { size: 40, colour: "#ffffff", bg: "#15803d", scale: 0.9 }); s.position.set(cx, 3.0, cz); world.add(s);
            continue;
        } else if (b.k === "Charging") {
            const m = new THREE.Mesh(new THREE.PlaneGeometry(w - 0.2, dep - 0.2), new THREE.MeshLambertMaterial({ color: 0xfde68a }));
            m.rotation.x = -Math.PI / 2; m.position.set(cx, 0.02, cz); world.add(m);
            if (!parked) { parkEquipment(x0, z, w, dep, (d.equipment ?? []).map(e => ({ name: e.n, kind: e.m }))); parked = true; }
        } else if (b.k === "Cage" && b.h) {
            // An aerosol cage that holds storage: its floor as gangway, a see-through fence around it; the cage rows stand inside.
            const m = new THREE.Mesh(new THREE.PlaneGeometry(w, dep), new THREE.MeshLambertMaterial({ color: 0x9aa3af }));
            m.rotation.x = -Math.PI / 2; m.position.set(cx, 0.016, cz); world.add(m);
            const fence = new THREE.Mesh(new THREE.BoxGeometry(w, 2.6, dep), new THREE.MeshLambertMaterial({ color: 0x94a3b8, transparent: true, opacity: 0.12, depthWrite: false }));
            fence.position.set(cx, 1.3, cz); world.add(fence);
            const edges = new THREE.LineSegments(new THREE.EdgesGeometry(fence.geometry), new THREE.LineBasicMaterial({ color: 0x475569 }));
            edges.position.copy(fence.position); world.add(edges);
        } else if (b.k === "Cage") {
            const m = new THREE.Mesh(new THREE.BoxGeometry(w, 2.6, dep), new THREE.MeshLambertMaterial({ color: 0x94a3b8, transparent: true, opacity: 0.28, depthWrite: false }));
            m.position.set(cx, 1.3, cz); world.add(m);
            const edges = new THREE.LineSegments(new THREE.EdgesGeometry(m.geometry), new THREE.LineBasicMaterial({ color: 0x475569 }));
            edges.position.copy(m.position); world.add(edges);
        } else {
            const m = new THREE.Mesh(new THREE.PlaneGeometry(w, dep), new THREE.MeshLambertMaterial({ color: b.k === "FreeArea" ? 0xbbf7d0 : 0xe5e7eb }));
            m.rotation.x = -Math.PI / 2; m.position.set(cx, 0.02, cz); world.add(m);
        }
        if (b.l) { const s = textSprite(b.h ? b.l : b.l + " (no stock)", { size: 40, scale: 1.3 }); s.position.set(cx, b.k === "Office" ? 5.2 : b.k === "Canteen" || b.k === "Washroom" ? 4.2 : b.k === "Charging" ? 6.2 : 3, cz); world.add(s); }
    }

    layout.obstacles.push(...equipmentSpots);   // the parked machines stand in the way when walking

    // Rack steel (instanced) and strip labels.
    const uprights = [], beams = [];
    for (const s of d.strips) {
        const z = rowZ(s.r);
        const lbl = textSprite(s.c, { size: 56, colour: s.f ? "#92400e" : "#1e3a8a", scale: s.f ? 0.9 : 1.0 });
        lbl.position.set((s.x0 - 1) * CELL - 1.2, s.f ? 2.2 : s.lv * LEVEL_H + 0.8, z + rowD(s.r) / 2);
        world.add(lbl);
        lbl.visible = state.mode === "overview";
        stripLabels.push(lbl);
        if (s.f) continue;
        const height = s.lv * LEVEL_H + 0.2;
        for (const [a, b] of stripRuns(d, s)) {
            for (let c = a; c <= b + 1; c++) {
                const x = (c - 1) * CELL;
                uprights.push([x, height / 2, z + 0.05, height], [x, height / 2, z + rowD(s.r) - 0.05, height]);
            }
            for (let c = a; c <= b; c++) {
                for (let lv = 2; lv <= s.lv + 1; lv++) {
                    const y = (lv - 1) * LEVEL_H - 0.06;
                    beams.push([cellX(c), y, z + 0.05], [cellX(c), y, z + rowD(s.r) - 0.05]);
                }
            }
        }
    }
    const upGeo = new THREE.BoxGeometry(0.08, 1, 0.08);
    const upMesh = new THREE.InstancedMesh(upGeo, new THREE.MeshLambertMaterial({ color: 0x1d4ed8 }), uprights.length);
    const m4 = new THREE.Matrix4();
    uprights.forEach(([x, y, z, h], i) => upMesh.setMatrixAt(i, m4.makeScale(1, h, 1).setPosition(x, y, z)));
    world.add(upMesh);
    const beamMesh = new THREE.InstancedMesh(new THREE.BoxGeometry(CELL - 0.08, BEAM_H, 0.06), new THREE.MeshLambertMaterial({ color: 0xf97316 }), beams.length);
    beams.forEach(([x, y, z], i) => beamMesh.setMatrixAt(i, m4.makeTranslation(x, y, z)));
    world.add(beamMesh);

    // Location codes on the beam faces, both aisle sides. A level's code sits on the beam under it; ground has no beam, so its code
    // shares the first beam with level -02: "▼ ground  ▲ level -02".
    const columns = new Map();
    for (const loc of d.locations) {
        if (loc.f) continue;
        const key = loc.r + "|" + loc.x;
        let col = columns.get(key);
        if (!col) columns.set(key, col = { r: loc.r, x: loc.x, codes: {} });
        col.codes[loc.lv] = loc.c;
    }
    for (const col of columns.values()) {
        const z = rowZ(col.r), dep = rowD(col.r), x = cellX(col.x);
        for (const [lvText, code] of Object.entries(col.codes)) {
            const lv = Number(lvText);
            if (lv === 1) continue;
            const parts = lv === 2 ? [col.codes[1] ? ["down", col.codes[1]] : null, ["up", code]].filter(Boolean) : [[null, code]];
            const y = (lv - 1) * LEVEL_H - 0.06;
            beamTags.push({ x, y, z: z + 0.05 - 0.032, back: true, parts, lv }, { x, y, z: z + dep - 0.05 + 0.032, back: false, parts, lv });
        }
        if (col.codes[1] && !col.codes[2]) {
            const y = LEVEL_H - 0.06;
            const parts = [["down", col.codes[1]]];
            beamTags.push({ x, y, z: z + 0.05 - 0.032, back: true, parts, lv: 2 }, { x, y, z: z + dep - 0.05 + 0.032, back: false, parts, lv: 2 });
        }
    }

    // Pallets, carton blocks and pick slots per location.
    const pallets = [], floorTiles = [];
    const slotMatrices = [];
    for (const loc of d.locations) {
        const x = cellX(loc.x), z = locZ(loc), dep = locD(loc);
        if (loc.f) {
            const lw = (loc.wd ?? 1) * CELL;   // F01's and the cages' floor locations are narrower / wider than a rack column
            const margin = Math.min(FLOOR_TAG_MARGIN, dep * 0.1);
            floorTiles.push([x, z + dep / 2, dep, lw]);
            slotMatrices.push(new THREE.Matrix4().makeScale(lw * 0.98, 1.8, dep * 0.98).setPosition(x, 0.9, z + dep / 2));
            slotLocs.push(loc);
            const places = Math.max(1, loc.mp);
            const pitch = (dep - 2 * margin) / places;
            // The location code painted on the floor at both ends, readable from the gangway on that side.
            const parts = [[null, loc.c]];
            beamTags.push({ x, y: 0.03, z: z + margin / 2 + 0.03, flat: true, flip: true, parts },
                          { x, y: 0.03, z: z + dep - margin / 2 - 0.03, flat: true, flip: false, parts });
            const palletLoads = floorPallets(loc, places);
            if (lw > dep) {
                // Wider than deep (the cage rows that run north-south): the pallets stand side by side across the location.
                const pitchX = (lw - 0.2) / places, pw = Math.min(PALLET_W, pitchX - 0.1), pd = Math.min(PALLET_D, dep - 2 * margin - 0.1);
                for (let k = 0; k < places; k++) {
                    const load = palletLoads[k];
                    if (!load) continue;
                    const px = x - lw / 2 + 0.1 + (k + 0.5) * pitchX;
                    pallets.push([px, PALLET_H / 2, z + dep / 2, pd, pw]);
                    addCartons(loc, load.segments, load.fraction, px, PALLET_H, z + dep / 2, pd, LOAD_MAX_FLOOR, 1, pw);
                }
                continue;
            }
            for (let k = 0; k < places; k++) {
                const pz = z + margin + (k + 0.5) * pitch;
                const pd = Math.min(PALLET_D, pitch - 0.1);
                const load = palletLoads[k];
                if (!load) continue;
                pallets.push([x, PALLET_H / 2, pz, pd]);
                addCartons(loc, load.segments, load.fraction, x, PALLET_H, pz, pd, LOAD_MAX_FLOOR, 1);
            }
        } else {
            const baseY = (loc.lv - 1) * LEVEL_H;
            slotMatrices.push(new THREE.Matrix4().makeScale(CELL * 0.98, LEVEL_H * 0.98, dep).setPosition(x, baseY + LEVEL_H / 2, z + dep / 2));
            slotLocs.push(loc);
            if (!loc.it) continue;
            pallets.push([x, baseY + PALLET_H / 2, z + dep / 2, PALLET_D]);
            const fraction = Math.min(1, Math.max(0.12, (loc.fp || 0) / 100));
            addCartons(loc, loc.it.map(it => ({ item: it, boxes: it.b })), fraction, x, baseY + PALLET_H, z + dep / 2, PALLET_D, LOAD_MAX_RACK, loc.lv);
        }
    }

    const palletMesh = new THREE.InstancedMesh(new THREE.BoxGeometry(PALLET_W, PALLET_H, 1), new THREE.MeshLambertMaterial({ color: 0xa16207 }), Math.max(1, pallets.length));
    palletMesh.count = pallets.length;
    pallets.forEach(([x, y, z, d2, w2], i) => palletMesh.setMatrixAt(i, m4.makeScale((w2 ?? PALLET_W) / PALLET_W, 1, d2).setPosition(x, y, z)));
    world.add(palletMesh);

    const tileMesh = new THREE.InstancedMesh(new THREE.PlaneGeometry(1, 1), new THREE.MeshLambertMaterial({ color: 0xd6c8a8 }), Math.max(1, floorTiles.length));
    tileMesh.count = floorTiles.length;
    const rot = new THREE.Matrix4().makeRotationX(-Math.PI / 2);
    floorTiles.forEach(([x, z, dep, lw], i) => tileMesh.setMatrixAt(i, new THREE.Matrix4().makeTranslation(x, 0.02, z).multiply(rot).multiply(new THREE.Matrix4().makeScale(lw - 0.08, dep - 0.12, 1))));
    world.add(tileMesh);

    slotMesh = new THREE.InstancedMesh(new THREE.BoxGeometry(1, 1, 1), new THREE.MeshBasicMaterial({ transparent: true, opacity: 0, depthWrite: false, colorWrite: false }), Math.max(1, slotMatrices.length));
    slotMesh.count = slotMatrices.length;
    slotMatrices.forEach((m, i) => slotMesh.setMatrixAt(i, m));
    world.add(slotMesh);

    // Carton block meshes: stock and waiting picks opaque, reservations (GIT-IN) see-through.
    const cardboard = cardboardTexture();
    const solid = blocks.filter(b => b.item.k !== "R"), glass = blocks.filter(b => b.item.k === "R");
    cartonMesh = new THREE.InstancedMesh(new THREE.BoxGeometry(1, 1, 1), new THREE.MeshLambertMaterial({ map: cardboard }), Math.max(1, solid.length));
    cartonMesh.count = solid.length;
    reservedMesh = new THREE.InstancedMesh(new THREE.BoxGeometry(1, 1, 1), new THREE.MeshLambertMaterial({ color: 0xffffff, transparent: true, opacity: 0.4, depthWrite: false }), Math.max(1, glass.length));
    reservedMesh.count = glass.length;
    for (const [mesh, list] of [[cartonMesh, solid], [reservedMesh, glass]]) {
        list.forEach((b, i) => {
            b.mesh = mesh; b.index = i;
            mesh.setMatrixAt(i, new THREE.Matrix4().makeScale(b.w, b.h, b.d).setPosition(b.x, b.y, b.z));
            mesh.setColorAt(i, new THREE.Color(0xffffff));
        });
        world.add(mesh);
    }

    fillToolbar(d);
    applyColours();
    drawMinimapBase();
    if (!state.initialised) { resetOverview(); state.initialised = true; }
    requestRender();
}

/** A floor location's pallets: each material at its own pallet size (as put-away counts them), its PKMs filling the pallets in turn. */
function floorPallets(loc, places) {
    const result = [];
    if (!loc.it) return result;
    const byMaterial = new Map();
    for (const it of loc.it) { if (!byMaterial.has(it.m)) byMaterial.set(it.m, []); byMaterial.get(it.m).push(it); }
    for (const items of byMaterial.values()) {
        const size = Math.max(1, items[0].s || 1);
        let current = null;
        for (const it of items) {
            let left = Number(it.b);
            while (left > 0.0001) {
                if (!current || current.boxes >= size - 0.0001) { current = { segments: [], boxes: 0, size }; result.push(current); }
                const take = Math.min(left, size - current.boxes);
                current.segments.push({ item: it, boxes: take });
                current.boxes += take; left -= take;
            }
        }
    }
    // More pallets than places (over capacity): the extra loads share the last place.
    while (result.length > places) { const extra = result.pop(); result[places - 1].segments.push(...extra.segments); result[places - 1].boxes += extra.boxes; }
    for (const p of result) p.fraction = Math.min(1, Math.max(0.12, p.boxes / p.size));
    return result;
}

/** One labelled carton block per material + PKM on the pallet: up to 3 side by side, more in layers. */
function addCartons(loc, segments, fraction, x, baseY, z, depth, maxH, level, palletW = PALLET_W) {
    const n = segments.length;
    if (n === 0) return;
    const cols = Math.min(n, 3), layers = Math.ceil(n / 3);
    const totalH = maxH * fraction;
    const layerH = totalH / layers;
    for (let layer = 0; layer < layers; layer++) {
        const row = segments.slice(layer * 3, layer * 3 + 3);
        const total = row.reduce((s, r) => s + Math.max(r.boxes, 0.0001), 0);
        let cursor = x - palletW / 2 + 0.02;
        const usable = palletW - 0.04;
        for (const seg of row) {
            const w = layers === 1 ? usable * Math.max(seg.boxes, 0.0001) / total : usable / cols;
            blocks.push({
                x: cursor + w / 2 - 0.01, y: baseY + layer * layerH + layerH / 2, z, w: Math.max(0.08, w - 0.02), h: Math.max(0.06, layerH - 0.02),
                d: depth - 0.04, loc, item: seg.item, boxes: seg.boxes, level
            });
            cursor += w;
        }
    }
}

// ---------- Colours, filters, search ----------
function locPasses(loc) {
    if (state.zone !== "" && String(loc.z) !== state.zone) return false;
    if (state.type !== "" && String(loc.t) !== state.type) return false;
    return true;
}

function highlightLevel() { return state.viewLevel ?? (state.mode === "lift" ? state.liftLevel : null); }

function itemMatches(item, term) { return String(item.m).includes(term) || String(item.d).toLowerCase().includes(term); }

function applyColours() {
    if (!cartonMesh) return;
    const term = state.find.trim().toLowerCase();
    const level = highlightLevel();
    const c = new THREE.Color();
    for (const b of blocks) {
        const loc = b.loc;
        if (state.colours === "natural") c.copy(b.item.k === "W" ? new THREE.Color(0xfb923c) : b.item.k === "R" ? new THREE.Color(0x60a5fa) : cartonColour(b.item));
        else c.setHex(BAND_COLOURS[state.colours === "fill" ? loc.fb : state.colours === "age" ? loc.ab : loc.sb] ?? 0xffffff);
        let dim = !locPasses(loc) || (level !== null && b.level !== level && !(loc.f && level === 1));
        if (term) dim = dim || !itemMatches(b.item, term);
        if (dim) c.lerp(DIM, state.mode === "lift" && !term ? 0.6 : 0.85);
        b.mesh.setColorAt(b.index, c);
    }
    cartonMesh.instanceColor && (cartonMesh.instanceColor.needsUpdate = true);
    reservedMesh.instanceColor && (reservedMesh.instanceColor.needsUpdate = true);
    updateLegend();
    labelsDirty = true;
    requestRender();
}

function updateLegend() {
    if (state.colours === "natural" || !data) { ui.legend.hidden = true; return; }
    const legend = state.colours === "fill" ? data.fillLegend : state.colours === "age" ? data.ageLegend : data.statusLegend;
    const title = ui.colours.options[ui.colours.selectedIndex].text;
    ui.legend.innerHTML = `<b>${esc(title)}</b>` + legend.map(l => `<span><i style="background:#${(BAND_COLOURS[l.band] ?? 0xffffff).toString(16).padStart(6, "0")}"></i>${esc(l.label)}</span>`).join("");
    ui.legend.hidden = false;
}

function runFind() {
    const term = state.find.trim().toLowerCase();
    state.findHits = [];
    state.findIndex = -1;
    if (term.length >= 2) {
        const seen = new Set();
        for (const loc of data.locations) {
            if (loc.it && !seen.has(loc.id) && loc.it.some(it => itemMatches(it, term))) { seen.add(loc.id); state.findHits.push(loc); }
        }
        state.findHits.sort((a, b) => a.c.localeCompare(b.c, undefined, { numeric: true }));
    }
    ui.findNav.hidden = term.length < 2;
    ui.findCount.textContent = term.length < 2 ? "" : `${state.findHits.length} location(s)`;
    applyColours();
}

function stepFind(delta) {
    if (state.findHits.length === 0) return;
    state.findIndex = (state.findIndex + delta + state.findHits.length) % state.findHits.length;
    ui.findCount.textContent = `${state.findIndex + 1} of ${state.findHits.length}`;
    goToLocation(state.findHits[state.findIndex]);
}

// Beam tag: white sticker, black code, a down / up triangle for the two codes on the first beam. Cached by text.
const beamCache = new Map();
function beamTexture(parts, floor = false) {
    const key = (floor ? "F|" : "") + parts.map(p => (p[0] || "") + p[1]).join("|");
    let tex = beamCache.get(key);
    if (tex) return tex;
    const c = document.createElement("canvas");
    const W = floor ? 320 : 640;   // floor tags are a yellow floor marking, half as long for the same height
    c.width = W; c.height = 64;
    const g = c.getContext("2d");
    g.fillStyle = floor ? "#facc15" : "#ffffff"; g.fillRect(0, 0, W, 64);
    g.strokeStyle = "#0f172a"; g.lineWidth = 3; g.strokeRect(1.5, 1.5, W - 3, 61);
    g.fillStyle = "#0f172a"; g.textBaseline = "middle"; g.font = "800 44px system-ui, sans-serif";
    const slot = W / parts.length;
    parts.forEach(([dir, code], i) => {
        const arrow = dir ? 34 : 0;
        const tw = Math.min(g.measureText(code).width, slot - arrow - 24);
        let x0 = i * slot + (slot - tw - arrow) / 2;
        if (dir) {
            g.beginPath();
            if (dir === "down") { g.moveTo(x0, 18); g.lineTo(x0 + 26, 18); g.lineTo(x0 + 13, 48); }
            else { g.moveTo(x0, 48); g.lineTo(x0 + 26, 48); g.lineTo(x0 + 13, 18); }
            g.closePath(); g.fill();
            x0 += arrow;
        }
        g.fillText(code, x0, 34, slot - arrow - 24);
        if (i > 0) { g.fillRect(i * slot - 1.5, 8, 3, 48); }
    });
    tex = new THREE.CanvasTexture(c);
    tex.colorSpace = THREE.SRGBColorSpace;
    tex.anisotropy = 4;
    beamCache.set(key, tex);
    if (beamCache.size > 1200) { const first = beamCache.keys().next().value; beamCache.get(first).dispose(); beamCache.delete(first); }
    return tex;
}

const beamPool = [];
function beamTagMesh(i) {
    if (!beamPool[i]) {
        const mesh = new THREE.Mesh(new THREE.PlaneGeometry(CELL - 0.14, BEAM_H - 0.02), new THREE.MeshBasicMaterial());
        scene.add(mesh);
        beamPool[i] = { mesh, material: mesh.material };
    }
    return beamPool[i];
}

function updateBeamTags(pos) {
    // Overview looks from further away: count from the camera, so zooming in to about 30 m shows the codes around the target.
    const radius = state.mode === "overview" ? (state.orbit.radius > 30 ? 0 : state.orbit.radius + BEAM_TAG_RADIUS) : BEAM_TAG_RADIUS;
    const r2 = radius * radius, near = [];
    if (radius > 0) {
        for (const t of beamTags) {
            if (!t.flat && (t.back ? pos.z > t.z : pos.z < t.z)) continue;          // only the faces turned towards the camera
            const dx = t.x - pos.x, dy = t.y - pos.y, dz = t.z - pos.z;
            const d2 = dx * dx + dy * dy + dz * dz;
            if (d2 <= r2) near.push([d2, t]);
        }
        near.sort((a, b) => a[0] - b[0]);
    }
    const count = Math.min(near.length, BEAM_TAG_MAX);
    for (let i = 0; i < count; i++) {
        const t = near[i][1], l = beamTagMesh(i);
        const tex = beamTexture(t.parts, !!t.flat);
        if (l.material.map !== tex) { l.material.map = tex; l.material.needsUpdate = true; }
        l.mesh.position.set(t.x, t.y, t.z);
        if (t.flat) { l.mesh.rotation.set(-Math.PI / 2, 0, t.flip ? Math.PI : 0); l.mesh.scale.set(1.05 / (CELL - 0.14), 0.21 / (BEAM_H - 0.02), 1); }
        else { l.mesh.rotation.set(0, t.back ? Math.PI : 0, 0); l.mesh.scale.set(1, 1, 1); }
        l.mesh.visible = true;
    }
    for (let i = count; i < beamPool.length; i++) beamPool[i].mesh.visible = false;
}

// ---------- Labels near the camera ----------
const labelPool = [];
const labelGeo = new THREE.PlaneGeometry(1, 1);
let labelsDirty = true, lastLabelPos = new THREE.Vector3(1e9, 0, 0), lastLabelTime = 0;

function labelMesh(i) {
    if (!labelPool[i]) {
        const front = new THREE.Mesh(labelGeo, new THREE.MeshBasicMaterial({ transparent: false }));
        const back = new THREE.Mesh(labelGeo, front.material);
        back.rotation.y = Math.PI;
        const g = new THREE.Group(); g.add(front); g.add(back);
        scene.add(g);
        labelPool[i] = { mesh: g, material: front.material, front, back };
    }
    return labelPool[i];
}

function updateLabels(now) {
    if (!data) return;
    const pos = camera.position;
    if (!labelsDirty && now - lastLabelTime < 250) return;
    if (!labelsDirty && pos.distanceToSquared(lastLabelPos) < 0.25) return;
    labelsDirty = false; lastLabelTime = now; lastLabelPos.copy(pos);
    let radius = state.mode === "overview" ? LABEL_RADIUS_OVERVIEW : LABEL_RADIUS_WALK;
    if (state.mode === "overview" && state.orbit.radius > 45) radius = 0;
    const term = state.find.trim().toLowerCase();
    const level = highlightLevel();
    const r2 = radius * radius;
    const near = [];
    if (radius > 0) {
        for (const b of blocks) {
            const dx = b.x - pos.x, dy = (b.y - pos.y) * 1.6, dz = b.z - pos.z;
            const d2 = dx * dx + dy * dy + dz * dz;
            if (d2 > r2) continue;
            if (!locPasses(b.loc) || (term && !itemMatches(b.item, term))) continue;
            if (level !== null && b.level !== level && !(b.loc.f && level === 1)) continue;
            near.push([d2, b]);
        }
        near.sort((a, b) => a[0] - b[0]);
    }
    const count = Math.min(near.length, LABEL_MAX);
    for (let i = 0; i < count; i++) {
        const b = near[i][1];
        const l = labelMesh(i);
        const tex = labelTexture(b.item);
        if (l.material.map !== tex) { l.material.map = tex; l.material.needsUpdate = true; }
        const w = Math.min(b.w * 0.94, 0.62), h = Math.min(b.h * 0.9, w * 0.625);
        const sw = h / 0.625;
        l.mesh.position.set(b.x, b.y, b.z);
        l.front.scale.set(sw, h, 1); l.back.scale.set(sw, h, 1);
        l.front.position.set(0, 0, b.d / 2 + 0.006); l.back.position.set(0, 0, -b.d / 2 - 0.006);
        l.mesh.visible = true;
    }
    for (let i = count; i < labelPool.length; i++) labelPool[i].mesh.visible = false;
    updateBeamTags(pos);
    requestRender();
}

// ---------- Camera modes ----------
function resetOverview() {
    const o = state.orbit;
    o.target.set(layout.width / 2, 0, layout.length / 2);
    o.radius = Math.max(layout.width, layout.length) * 0.95;
    o.theta = -0.5; o.phi = 0.85;
}

function setMode(mode) {
    const previous = state.mode;
    state.mode = mode;
    document.querySelectorAll(".tb-modes button").forEach(b => b.classList.toggle("active", b.dataset.mode === mode));
    ui.liftPanel.hidden = mode !== "lift";
    truck.group.visible = mode === "lift";
    // The joystick shows on every device in Walk and Lift (a mouse can drag it too).
    ui.joystick.hidden = mode === "overview";
    if (mode === "walk" && previous === "overview" && startAtOffice()) { /* Walk starts at the office */ }
    else if (mode !== "overview" && previous === "overview") startInRackAisle(state.orbit.target.x, state.orbit.target.z);
    stripLabels.forEach(l => { l.visible = mode === "overview"; });
    if (mode === "walk") state.walk.targetY = EYE;
    // In the cage, look a little down so the cage front and the pallet ahead are both in view.
    if (mode === "lift") { buildLiftButtons(); state.walk.pitch = -0.32; setLiftLevel(state.liftLevel); }
    if (mode === "walk" && previous === "lift") state.walk.pitch = 0;
    showHint();
    applyColours();
}

function showHint() {
    const hints = {
        overview: isTouch ? "Drag to turn · pinch to zoom · two fingers to move · tap a pallet for details" : "Drag to turn · right-drag to move · wheel to zoom · click a pallet for details",
        walk: isTouch ? "Joystick: up / down to walk, left / right to turn · drag to look · tap a pallet" : "W / S or ↑ ↓ to walk · A / D or ← → to turn (or the joystick) · drag to look · click a pallet",
        lift: isTouch ? "Pick a level (-01 to -06) · joystick to drive along the aisle and turn" : "Level buttons or Q / E to go down / up · ↑ ↓ to drive · ← → to turn"
    };
    ui.hint.textContent = hints[state.mode];
    clearTimeout(showHint.timer);
    showHint.timer = setTimeout(() => { ui.hint.textContent = ""; }, 6000);
}

/** Eye height in the cage for a level: the cage floor about half a metre below the level's beam, so the operator looks straight at
 * the pallet (level 1 = cage on the ground). */
function liftY(level) { return Math.max(0, (level - 1) * LEVEL_H - 0.5) + CAGE_EYE; }

function setLiftLevel(level) {
    state.liftLevel = Math.max(1, Math.min(data?.maxLevel ?? 1, level));
    state.walk.targetY = liftY(state.liftLevel);
    ui.liftBadge.textContent = levelName(state.liftLevel);
    ui.liftLevels.querySelectorAll("button").forEach(b => b.classList.toggle("active", Number(b.dataset.level) === state.liftLevel));
    applyColours();
}

function buildLiftButtons() {
    if (ui.liftLevels.childElementCount === (data?.maxLevel ?? 0)) return;
    ui.liftLevels.innerHTML = "";
    for (let lv = 1; lv <= (data?.maxLevel ?? 1); lv++) {
        const b = document.createElement("button");
        b.type = "button"; b.dataset.level = lv; b.textContent = `-${String(lv).padStart(2, "0")}`; b.title = levelName(lv);
        b.addEventListener("click", () => setLiftLevel(lv));
        ui.liftLevels.appendChild(b);
    }
}

function blocked(x, z) {
    const b = layout.bounds;
    if (x < b.x0 + BODY_R || x > b.x1 - BODY_R || z < b.z0 + BODY_R || z > b.z1 - BODY_R) return true;
    for (const o of layout.obstacles) {
        if (x > o.x0 - BODY_R && x < o.x1 + BODY_R && z > o.z0 - BODY_R && z < o.z1 + BODY_R) return true;
    }
    return false;
}

/** Puts the walker on the nearest free floor (gangway, aisle or staging) to a point. */
function placeWalkerNear(x, z) {
    let best = null;
    for (let r = 0; r < 80 && !best; r += 0.5) {
        for (let a = 0; a < 16; a++) {
            const px = x + Math.cos(a / 16 * Math.PI * 2) * r, pz = z + Math.sin(a / 16 * Math.PI * 2) * r;
            if (!blocked(px, pz)) { best = [px, pz]; break; }
        }
    }
    if (!best) best = [layout.bounds.x0 + 1, layout.length / 2];
    state.walk.x = best[0]; state.walk.z = best[1];
}

/** Starts Walk / Lift in the rack aisle nearest a point, looking along the aisle, so the first view is racks with stock. */
/** Walk starts at the office (east side, beside F01): on the free floor just outside it, looking west into the warehouse.
 *  Returns false when the warehouse has no office block, so the caller falls back to a rack aisle. */
function startAtOffice() {
    const office = data.blocks.find(b => b.k === "Office" && b.l === "Office") ?? data.blocks.find(b => b.k === "Office");
    if (!office) return false;
    const x0 = (office.x - 1) * CELL, z = rowZ(office.r) + rowsDepth(data, layout.z0, office.r, office.rs) / 2;
    placeWalkerNear(x0 - 1.0, z);
    state.walk.yaw = Math.PI / 2;   // looking west
    state.walk.pitch = 0;
    return true;
}

function startInRackAisle(x, z) {
    let best = null;
    data.rows.forEach((r, i) => {
        if (r.k !== "aisle") return;
        const nextToRack = data.rows[i - 1]?.k === "rack" || data.rows[i + 1]?.k === "rack";
        if (!nextToRack) return;
        const cz = rowZ(i) + rowD(i) / 2;
        if (!best || Math.abs(cz - z) < Math.abs(best - z)) best = cz;
    });
    if (best === null) { placeWalkerNear(x, z); return; }
    state.walk.x = Math.max(1, Math.min(layout.width - 1, x));
    state.walk.z = best;
    if (blocked(state.walk.x, state.walk.z)) placeWalkerNear(state.walk.x, best);
    state.walk.yaw = -Math.PI / 2;   // looking east along the aisle
    state.walk.pitch = 0;
}

/** Flies (overview) or walks / lifts (walk, lift) to a location and opens its details. */
function goToLocation(loc) {
    if (!loc) return;
    const x = cellX(loc.x), z = locZ(loc), dep = locD(loc), cz = z + dep / 2;
    if (state.mode === "overview") {
        state.orbit.target.set(x, loc.f ? 1 : (loc.lv - 1) * LEVEL_H + 0.8, cz);
        state.orbit.radius = 14; state.orbit.phi = 1.05;
    } else {
        // Stand in the aisle or gangway in front, facing the location.
        const before = loc.r > 0 && ["aisle", "gangway"].includes(data.rows[loc.r - 1].k);
        // 1.35 m off the rack face: the reach truck's cage then stands just short of the pallets and its body fits the 3 m aisle.
        const standZ = before ? z - 1.35 : z + dep + 1.35;
        state.walk.x = x; state.walk.z = standZ;
        if (blocked(x, standZ)) placeWalkerNear(x, standZ);
        state.walk.yaw = before ? Math.PI : 0;
        state.walk.pitch = state.mode === "lift" ? -0.32 : 0;
        if (!loc.f && loc.lv > 1 && state.mode !== "lift") setMode("lift");
        if (state.mode === "lift") setLiftLevel(loc.f ? 1 : loc.lv);
    }
    select(loc);
    requestRender();
}

function updateCamera(dt) {
    if (state.mode === "overview") {
        const o = state.orbit;
        o.phi = Math.max(0.12, Math.min(1.45, o.phi));
        o.radius = Math.max(3, Math.min(400, o.radius));
        camera.position.set(
            o.target.x + o.radius * Math.sin(o.phi) * Math.sin(o.theta),
            o.target.y + o.radius * Math.cos(o.phi),
            o.target.z + o.radius * Math.sin(o.phi) * Math.cos(o.theta));
        camera.lookAt(o.target);
        return false;
    }
    const w = state.walk;
    let fx = 0, fz = 0;
    const k = state.keys;
    if (k.has("KeyW") || k.has("ArrowUp")) fz += 1;
    if (k.has("KeyS") || k.has("ArrowDown")) fz -= 1;
    // Left / right (A, D, arrow keys, joystick sideways) turn on the spot; Z and C step sideways.
    let turn = 0;
    if (k.has("KeyA") || k.has("ArrowLeft")) turn += 1;
    if (k.has("KeyD") || k.has("ArrowRight")) turn -= 1;
    turn -= state.joy.x;
    if (k.has("KeyZ")) fx -= 1;
    if (k.has("KeyC")) fx += 1;
    fz += -state.joy.y;
    let moving = false;
    if (turn !== 0) { w.yaw += turn * TURN_SPEED * dt; moving = true; }
    if (fx !== 0 || fz !== 0) {
        const len = Math.min(1, Math.hypot(fx, fz));
        const speed = WALK_SPEED * (k.has("ShiftLeft") || k.has("ShiftRight") ? 2 : 1) * dt * len / Math.hypot(fx, fz);
        const sin = Math.sin(w.yaw), cos = Math.cos(w.yaw);
        const dx = (-sin * fz + cos * fx) * speed, dz = (-cos * fz - sin * fx) * speed;
        if (!blocked(w.x + dx, w.z)) w.x += dx;
        if (!blocked(w.x, w.z + dz)) w.z += dz;
        moving = true;
    }
    if (k.has("KeyE") && state.mode === "lift") { k.delete("KeyE"); setLiftLevel(state.liftLevel + 1); }
    if (k.has("KeyQ") && state.mode === "lift") { k.delete("KeyQ"); setLiftLevel(state.liftLevel - 1); }
    const dy = w.targetY - w.y;
    if (Math.abs(dy) > 0.01) { w.y += Math.sign(dy) * Math.min(Math.abs(dy), 4.5 * dt); moving = true; } else w.y = w.targetY;
    if (state.mode === "lift") {
        // Ride the truck: it stands where the operator is, facing the same way, the cage at the operator's feet.
        truck.group.position.set(w.x + Math.sin(w.yaw) * 0.5, 0, w.z + Math.cos(w.yaw) * 0.5);
        truck.group.rotation.y = w.yaw;
        truck.setHeight(Math.max(0, w.y - CAGE_EYE));
    }
    camera.position.set(w.x, w.y, w.z);
    const dir = new THREE.Vector3(-Math.sin(w.yaw) * Math.cos(w.pitch), Math.sin(w.pitch), -Math.cos(w.yaw) * Math.cos(w.pitch));
    camera.lookAt(camera.position.clone().add(dir));
    return moving;
}

// ---------- Selection and details ----------
const raycaster = new THREE.Raycaster();
function pick(clientX, clientY) {
    if (!slotMesh) return;
    const rect = canvas.getBoundingClientRect();
    const v = new THREE.Vector2(((clientX - rect.left) / rect.width) * 2 - 1, -((clientY - rect.top) / rect.height) * 2 + 1);
    raycaster.setFromCamera(v, camera);
    const hits = raycaster.intersectObject(slotMesh, false);
    const hit = hits.find(h => h.instanceId !== undefined && slotLocs[h.instanceId] && h.distance > 0.3);
    if (hit) select(slotLocs[hit.instanceId]); else closePanel();
}

function select(loc) {
    selected = loc;
    const x = cellX(loc.x), z = locZ(loc), dep = locD(loc);
    if (loc.f) { outline.scale.set((loc.wd ?? 1) * CELL, 1.8, dep); outline.position.set(x, 0.9, z + dep / 2); }
    else { outline.scale.set(CELL, LEVEL_H, dep + 0.05); outline.position.set(x, (loc.lv - 1) * LEVEL_H + LEVEL_H / 2, z + dep / 2); }
    outline.visible = true;
    renderPanel(loc);
    requestRender();
}

function closePanel() {
    selected = null; outline.visible = false; ui.panel.hidden = true; requestRender();
}

function renderPanel(loc) {
    const strip = data.strips.find(s => s.id === loc.rk);
    const kindName = { S: "In stock", R: "Reserved (GIT-IN)", W: "Waiting pick (GIT-OUT)" };
    const fillPct = Math.min(100, loc.fp || 0);
    const items = loc.it || [];
    let html = `<h2>${esc(loc.c)}</h2>
        <div class="sub">${esc(loc.zf != null ? "Cage row" : loc.f ? "Floor area" : "Rack")} ${esc(strip?.c ?? loc.c.split("-")[0])} · ${esc(loc.f ? "Floor" : levelName(loc.lv))} · ${esc(data.zones[loc.z])} · ${esc(data.types[loc.t])}${loc.a ? "" : " · <b>Inactive</b>"}</div>
        <div class="fill">${esc(loc.ft)}<div class="bar"><i style="width:${fillPct}%;background:#${(BAND_COLOURS[loc.fb] ?? 0x16a34a).toString(16).padStart(6, "0")}"></i></div></div>`;
    if (items.length === 0) html += `<div class="empty">Nothing stored here.</div>`;
    for (const it of items) {
        html += `<div class="item"><div class="code">${esc(it.m)}</div><div class="desc">${esc(it.d)}</div>
            <div class="meta"><span>PKM ${esc(it.p)} · ${fmt(it.b)} box(es)${loc.f ? ` · ${it.s}/pallet` : ""}</span><span class="kind kind-${it.k}">${kindName[it.k]}</span></div></div>`;
    }
    if (loc.gi) html += `<div class="refs"><b>GIT-IN (put-away not submitted):</b> ${loc.gi.map(esc).join(", ")}</div>`;
    if (loc.go) html += `<div class="refs"><b>GIT-OUT (waiting to be picked):</b> ${loc.go.map(esc).join(", ")}</div>`;
    html += `<div class="refs">Stock age: ${esc(loc.at)} · Status: ${esc(loc.st)}</div>`;
    if (config.host === "web") {
        const area = loc.f ? `/floor-map?warehouse=${data.warehouseId}&area=${loc.rk}` : `/racks/${loc.rk}/layout`;
        html += `<div class="links"><a href="${area}" target="_top">${loc.f ? "Open Floor Map" : "Open rack map"}</a>
            <a href="/reports/location-stock?search=${encodeURIComponent(loc.c)}" target="_top">Location stock</a></div>`;
    }
    ui.panelBody.innerHTML = html;
    ui.panel.hidden = false;
}

// ---------- Mini-map ----------
let minimapBase = null;
function minimapTransform() {
    const W = ui.minimap.width, H = ui.minimap.height;
    const b = layout.bounds;
    const s = Math.min((W - 8) / (b.x1 - b.x0), (H - 8) / (b.z1 - b.z0));
    const ox = (W - (b.x1 - b.x0) * s) / 2, oz = (H - (b.z1 - b.z0) * s) / 2;
    return { s, toPx: (x, z) => [ox + (x - b.x0) * s, oz + (z - b.z0) * s], toWorld: (px, pz) => [(px - ox) / s + b.x0, (pz - oz) / s + b.z0] };
}

function drawMinimapBase() {
    const c = document.createElement("canvas");
    c.width = ui.minimap.width; c.height = ui.minimap.height;
    const g = c.getContext("2d");
    const t = minimapTransform();
    g.fillStyle = "#eef2f7"; g.fillRect(0, 0, c.width, c.height);
    const rect = (x0, z0, x1, z1, colour) => { const [a, b] = t.toPx(x0, z0), [e, f] = t.toPx(x1, z1); g.fillStyle = colour; g.fillRect(a, b, Math.max(1, e - a), Math.max(1, f - b)); };
    const firstEdge = data.rows.findIndex(r => r.k === "edge");
    rect(layout.bounds.x0, 0, 0, firstEdge > 0 ? layout.z0[firstEdge - 1] : layout.length, "#bfdbfe");
    rect(layout.width, 0, layout.bounds.x1, layout.length, "#bfdbfe");
    for (const bl of data.blocks) {
        if (bl.k === "StripLabel") continue;
        const colour = { Office: "#94a3b8", Cage: "#cbd5e1", FreeArea: "#bbf7d0", Gangway: "#d1d5db", Canteen: "#fecdd3", Washroom: "#bae6fd", Charging: "#fde68a", Exit: "#16a34a" }[bl.k] ?? "#e5e7eb";
        rect((bl.x - 1) * CELL, rowZ(bl.r), (bl.x - 1 + bl.w) * CELL, rowZ(bl.r) + rowsDepth(data, layout.z0, bl.r, bl.rs), colour);
    }
    for (const s of data.strips) rect((s.x0 - 1) * CELL, rowZ(s.r), s.x1 * CELL, rowZ(s.r) + rowD(s.r), s.f ? "#d6b98a" : "#3b82f6");
    for (const l of data.locations) {
        if (l.zf == null) continue;
        const w = (l.wd ?? 1) * CELL, x = cellX(l.x);
        rect(x - w / 2 + 0.05, locZ(l) + 0.05, x + w / 2 - 0.05, locZ(l) + locD(l) - 0.05, "#d6b98a");
    }
    minimapBase = c;
}

function drawMinimap() {
    if (!minimapBase) return;
    const g = ui.minimap.getContext("2d");
    g.drawImage(minimapBase, 0, 0);
    const t = minimapTransform();
    const [px, pz] = t.toPx(camera.position.x, camera.position.z);
    const yaw = state.mode === "overview" ? Math.atan2(state.orbit.target.x - camera.position.x, state.orbit.target.z - camera.position.z) : Math.PI + state.walk.yaw;
    g.save(); g.translate(px, pz); g.rotate(-yaw + Math.PI);
    g.fillStyle = "#dc2626"; g.beginPath(); g.moveTo(0, -7); g.lineTo(5, 5); g.lineTo(-5, 5); g.closePath(); g.fill();
    g.restore();
    if (selected) { const [sx, sz] = t.toPx(cellX(selected.x), locZ(selected) + locD(selected) / 2); g.strokeStyle = "#4f46e5"; g.lineWidth = 2; g.strokeRect(sx - 3, sz - 3, 6, 6); }
}

ui.minimap.addEventListener("click", e => {
    if (!layout) return;
    const rect = ui.minimap.getBoundingClientRect();
    const t = minimapTransform();
    const [x, z] = t.toWorld((e.clientX - rect.left) * ui.minimap.width / rect.width, (e.clientY - rect.top) * ui.minimap.height / rect.height);
    if (state.mode === "overview") { state.orbit.target.set(x, 0, z); state.orbit.radius = Math.min(state.orbit.radius, 40); }
    else placeWalkerNear(x, z);
    labelsDirty = true; requestRender();
});

// ---------- Input ----------
const pointers = new Map();
let dragStart = null, pinchStart = null;

canvas.addEventListener("pointerdown", e => {
    canvas.setPointerCapture(e.pointerId);
    pointers.set(e.pointerId, { x: e.clientX, y: e.clientY, button: e.button });
    dragStart = { x: e.clientX, y: e.clientY, moved: false };
    if (pointers.size === 2) {
        const [a, b] = [...pointers.values()];
        pinchStart = { dist: Math.hypot(a.x - b.x, a.y - b.y), radius: state.orbit.radius, mid: { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 } };
    }
});

canvas.addEventListener("pointermove", e => {
    const p = pointers.get(e.pointerId);
    if (!p) return;
    const dx = e.clientX - p.x, dy = e.clientY - p.y;
    p.x = e.clientX; p.y = e.clientY;
    if (dragStart && Math.hypot(e.clientX - dragStart.x, e.clientY - dragStart.y) > 6) dragStart.moved = true;
    if (pointers.size === 2 && pinchStart && state.mode === "overview") {
        const [a, b] = [...pointers.values()];
        const dist = Math.hypot(a.x - b.x, a.y - b.y);
        state.orbit.radius = pinchStart.radius * pinchStart.dist / Math.max(dist, 1);
        const mid = { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 };
        pan(mid.x - pinchStart.mid.x, mid.y - pinchStart.mid.y);
        pinchStart.mid = mid;
    } else if (state.mode === "overview") {
        if (p.button === 2 || e.shiftKey) pan(dx, dy);
        else { state.orbit.theta -= dx * 0.005; state.orbit.phi -= dy * 0.005; }
    } else {
        state.walk.yaw -= dx * 0.004;
        state.walk.pitch = Math.max(-1.2, Math.min(1.2, state.walk.pitch - dy * 0.004));
    }
    labelsDirty = true;
    requestRender();
});

function endPointer(e) {
    const wasTap = dragStart && !dragStart.moved && pointers.size === 1;
    pointers.delete(e.pointerId);
    if (pointers.size < 2) pinchStart = null;
    if (wasTap && e.type === "pointerup") pick(e.clientX, e.clientY);
    if (pointers.size === 0) dragStart = null;
}
canvas.addEventListener("pointerup", endPointer);
canvas.addEventListener("pointercancel", endPointer);
canvas.addEventListener("contextmenu", e => e.preventDefault());
canvas.addEventListener("wheel", e => {
    e.preventDefault();
    if (state.mode === "overview") state.orbit.radius *= Math.exp(e.deltaY * 0.001);
    else if (state.mode === "lift") setLiftLevel(state.liftLevel + (e.deltaY < 0 ? 1 : -1));
    labelsDirty = true; requestRender();
}, { passive: false });

function pan(dx, dy) {
    const o = state.orbit;
    const scale = o.radius * 0.0016;
    const sin = Math.sin(o.theta), cos = Math.cos(o.theta);
    o.target.x -= (cos * dx - sin * dy * 1) * scale;
    o.target.z -= (-sin * dx - cos * dy * 1) * scale;
}

addEventListener("keydown", e => {
    if (e.target instanceof HTMLInputElement || e.target instanceof HTMLSelectElement) return;
    state.keys.add(e.code);
    if (e.code === "Escape") closePanel();
    requestRender();
});
addEventListener("keyup", e => state.keys.delete(e.code));
addEventListener("blur", () => state.keys.clear());

// Touch joystick (walk and lift).
let joyPointer = null;
ui.joystick.addEventListener("pointerdown", e => { joyPointer = e.pointerId; ui.joystick.setPointerCapture(e.pointerId); moveJoy(e); });
ui.joystick.addEventListener("pointermove", e => { if (e.pointerId === joyPointer) moveJoy(e); });
const endJoy = e => { if (e.pointerId !== joyPointer) return; joyPointer = null; state.joy.x = state.joy.y = 0; ui.knob.style.transform = ""; };
ui.joystick.addEventListener("pointerup", endJoy);
ui.joystick.addEventListener("pointercancel", endJoy);
function moveJoy(e) {
    const r = ui.joystick.getBoundingClientRect();
    let x = (e.clientX - r.left - r.width / 2) / (r.width / 2), y = (e.clientY - r.top - r.height / 2) / (r.height / 2);
    const len = Math.hypot(x, y); if (len > 1) { x /= len; y /= len; }
    state.joy.x = x; state.joy.y = y;
    ui.knob.style.transform = `translate(${x * 34}px, ${y * 34}px)`;
    requestRender();
}

// Toolbar.
document.querySelectorAll(".tb-modes button").forEach(b => b.addEventListener("click", () => setMode(b.dataset.mode)));
$("btn-options").addEventListener("click", () => { const open = ui.toolbar.classList.toggle("open"); $("btn-options").setAttribute("aria-expanded", String(open)); });
ui.colours.addEventListener("change", () => { state.colours = ui.colours.value; applyColours(); });
ui.level.addEventListener("change", () => { state.viewLevel = ui.level.value ? Number(ui.level.value) : null; applyColours(); });
ui.zone.addEventListener("change", () => { state.zone = ui.zone.value; applyColours(); });
ui.type.addEventListener("change", () => { state.type = ui.type.value; applyColours(); });
let findTimer = null;
ui.find.addEventListener("input", () => { clearTimeout(findTimer); findTimer = setTimeout(() => { state.find = ui.find.value; runFind(); }, 250); });
ui.find.addEventListener("keydown", e => { if (e.key === "Enter") { state.find = ui.find.value; if (state.findHits.length === 0) runFind(); stepFind(1); } });
$("find-next").addEventListener("click", () => stepFind(1));
$("find-prev").addEventListener("click", () => stepFind(-1));
const doGoto = () => {
    const code = ui.goto.value.trim().toUpperCase();
    if (!code) return;
    const loc = locByCode.get(code) ?? data.locations.find(l => l.c.toUpperCase().startsWith(code));
    if (loc) { goToLocation(loc); ui.toolbar.classList.remove("open"); }
    else { ui.hint.textContent = `No location ${code} in this warehouse.`; setTimeout(() => { ui.hint.textContent = ""; }, 4000); }
};
$("btn-goto").addEventListener("click", doGoto);
ui.goto.addEventListener("keydown", e => { if (e.key === "Enter") doGoto(); });
$("btn-refresh").addEventListener("click", () => load(true));
$("panel-close").addEventListener("click", closePanel);
$("lift-up").addEventListener("click", () => setLiftLevel(state.liftLevel + 1));
$("lift-down").addEventListener("click", () => setLiftLevel(state.liftLevel - 1));
ui.whSel.addEventListener("change", () => { config.warehouseId = Number(ui.whSel.value); state.initialised = false; load(false); });

function fillToolbar(d) {
    ui.name.textContent = `Warehouse 3D · ${d.warehouseName}${d.warehouseCode ? ` (${d.warehouseCode})` : ""}`;
    ui.asOf.textContent = `Stock as of ${new Date(d.asOfUtc).toLocaleString("en-IN", { day: "2-digit", month: "short", hour: "2-digit", minute: "2-digit" })} · ${d.locations.length.toLocaleString("en-IN")} locations`;
    const keep = ui.level.value;
    ui.level.innerHTML = `<option value="">All levels</option>` + Array.from({ length: d.maxLevel }, (_, i) => `<option value="${i + 1}">${levelName(i + 1)}</option>`).join("");
    ui.level.value = keep;
    ui.zone.innerHTML = `<option value="">All zones</option>` + d.zones.map((z, i) => `<option value="${i}">${esc(z)}</option>`).join("");
    ui.zone.value = state.zone; ui.zoneWrap.hidden = d.zones.length < 2;
    ui.type.innerHTML = `<option value="">All types</option>` + d.types.map((t, i) => `<option value="${i}">${esc(t)}</option>`).join("");
    ui.type.value = state.type; ui.typeWrap.hidden = d.types.length < 2;
    ui.liftLevels.innerHTML = "";
    buildLiftButtons();
}

// ---------- Loading ----------
async function api(path) {
    const headers = { Accept: "application/json" };
    if (config.token) headers.Authorization = `Bearer ${config.token}`;
    const response = await fetch(config.apiBase + path, { headers, credentials: "same-origin" });
    if (response.status === 401) { postToApp({ type: "unauthorized" }); throw new Error("Your session has ended. Please sign in again."); }
    if (response.status === 403) throw new Error("You do not have access to the warehouse 3D view.");
    if (!response.ok) {
        let message = `Could not load the warehouse (${response.status}).`;
        try { const body = await response.json(); message = body.message || message; } catch { /* keep the default */ }
        throw new Error(message);
    }
    return response.json();
}

let loadedOnce = false;
async function load(keepView) {
    ui.loading.hidden = false; ui.loading.classList.remove("error");
    ui.loadingText.textContent = loadedOnce ? "Loading the latest stock..." : "Loading the warehouse...";
    try {
        if (!config.warehouseId || !loadedOnce) {
            const warehouses = await api("/api/warehouse-3d/warehouses");
            if (warehouses.length === 0) throw new Error("No warehouse is assigned to you.");
            if (!config.warehouseId || !warehouses.some(w => w.id === config.warehouseId)) config.warehouseId = warehouses[0].id;
            ui.whSel.innerHTML = warehouses.map(w => `<option value="${w.id}">${esc(w.name)}${w.code ? ` (${esc(w.code)})` : ""}</option>`).join("");
            ui.whSel.value = String(config.warehouseId);
            ui.whWrap.hidden = warehouses.length < 2;
        }
        const d = await api(`/api/warehouse-3d/${config.warehouseId}`);
        const keepSelected = selected?.id;
        if (!keepView) state.initialised = false;
        buildScene(d);
        if (keepSelected && locById.has(keepSelected)) select(locById.get(keepSelected));
        if (state.find) runFind();
        ui.loading.hidden = true;
        if (!loadedOnce) {
            loadedOnce = true;
            showHint();
            if (config.goto) { const loc = locByCode.get(config.goto.toUpperCase()); if (loc) goToLocation(loc); }
        }
    } catch (err) {
        ui.loading.classList.add("error");
        ui.loadingText.textContent = err.message || "Could not load the warehouse.";
    }
}

// Reload the stock every 5 minutes while the viewer is open and visible.
setInterval(() => { if (document.visibilityState === "visible" && loadedOnce) load(true); }, 5 * 60 * 1000);

// ---------- Render loop ----------
function resize() {
    const w = canvas.clientWidth, h = canvas.clientHeight;
    if (canvas.width !== Math.floor(w * renderer.getPixelRatio()) || canvas.height !== Math.floor(h * renderer.getPixelRatio())) {
        renderer.setSize(w, h, false);
        camera.aspect = w / Math.max(h, 1);
        camera.updateProjectionMatrix();
        requestRender();
    }
}
addEventListener("resize", resize);

let last = performance.now();
function frame(now) {
    const dt = Math.min(0.1, (now - last) / 1000);
    last = now;
    resize();
    if (layout) {
        const moving = updateCamera(dt);
        if (moving) { labelsDirty = true; needsRender = true; }
        updateLabels(now);
        if (state.keys.size > 0 || state.joy.x || state.joy.y) needsRender = true;
    }
    if (needsRender && layout) {
        renderer.render(scene, camera);
        drawMinimap();
        needsRender = false;
    }
    requestAnimationFrame(frame);
}
requestAnimationFrame(frame);
load(false);

// Test hook (used by the automated checks): the current model summary.
window.__wms3dState = () => ({ loaded: loadedOnce, mode: state.mode, locations: data?.locations.length ?? 0, blocks: blocks.length, selected: selected?.c ?? null, liftLevel: state.liftLevel, pos: [+state.walk.x.toFixed(2), +state.walk.z.toFixed(2)], yaw: +state.walk.yaw.toFixed(2) });
