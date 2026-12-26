import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const CONFIG_PATH = process.env.WX_LOC_CONFIG || path.resolve(process.cwd(), "wx-location-config.json");
const STATUS_PATH = process.env.WX_LOC_STATUS || path.resolve(process.cwd(), "wx-location-status.txt");
const PLUGIN_DIR = path.dirname(fileURLToPath(import.meta.url));
let markerIconBase64 = "";
try {
    markerIconBase64 = fs.readFileSync(
        path.resolve(PLUGIN_DIR, "..", "map", "vendor", "leaflet", "images", "marker-icon.png")
    ).toString("base64");
} catch (e) {}

const DEFAULT_CONFIG = {
    enabled: false,
    latitude: 39.9042,
    longitude: 116.4074,
    accuracy: 10,
    altitude: 50,
    speed: 0,
    moveSpeed: 2.0,
    moveMode: "random",
    moveRadius: 15,
    route: [],
    name: "自定义位置",
    address: "",
};

function sanitize(raw) {
    const out = { ...DEFAULT_CONFIG, ...(raw && typeof raw === "object" ? raw : {}) };
    out.enabled = !!out.enabled;
    out.latitude = Number(out.latitude);
    out.longitude = Number(out.longitude);
    out.accuracy = Number(out.accuracy);
    out.altitude = Number(out.altitude);
    out.speed = Number(out.speed);
    out.moveSpeed = Number(out.moveSpeed);
    out.moveRadius = Number(out.moveRadius);
    if (!Array.isArray(out.route)) out.route = [];
    out.route = out.route.map(function (p) {
        if (Array.isArray(p) && p.length >= 2) return [Number(p[0]), Number(p[1])];
        if (p && typeof p === "object") return [Number(p.latitude), Number(p.longitude)];
        return null;
    }).filter(function (p) {
        return p && Number.isFinite(p[0]) && Number.isFinite(p[1]) &&
            p[0] >= -90 && p[0] <= 90 && p[1] >= -180 && p[1] <= 180;
    });
    if (out.route.length > 5000) out.route = out.route.slice(0, 5000);
    if (!Number.isFinite(out.latitude) || out.latitude < -90 || out.latitude > 90) {
        throw new Error("latitude must be between -90 and 90");
    }
    if (!Number.isFinite(out.longitude) || out.longitude < -180 || out.longitude > 180) {
        throw new Error("longitude must be between -180 and 180");
    }
    if (!Number.isFinite(out.accuracy) || out.accuracy <= 0) out.accuracy = 10;
    if (!Number.isFinite(out.altitude)) out.altitude = 0;
    if (!Number.isFinite(out.speed)) out.speed = 0;
    if (!Number.isFinite(out.moveSpeed) || out.moveSpeed < 0) out.moveSpeed = 2.0;
    if (!Number.isFinite(out.moveRadius) || out.moveRadius < 2) out.moveRadius = 15;
    if (out.moveMode !== "none" && out.moveMode !== "route" && out.moveMode !== "circle") {
        out.moveMode = "random";
    }
    out.name = typeof out.name === "string" && out.name ? out.name : "自定义位置";
    out.address = typeof out.address === "string" ? out.address : "";
    return out;
}

/*
 * Runs inside the mini-program appservice (the execution context that has
 * wx + Page/getApp). Keep this function ES5-compatible and self-contained;
 * it is injected with Runtime.evaluate and later calls read the live config
 * from globalThis.__WX_LOC_FAKE_CFG__.
 */
function installInPage(cfg, iconBase64) {
    var g = globalThis;
    if (!g.wx || typeof g.wx !== "object") {
        return { ok: false, reason: "wx not found" };
    }
    g.__WX_LOC_FAKE_CFG__ = cfg;
    var KEY = "__WX_LOC_FAKE_STATE_V1__";
    var st = g[KEY];
    if (!st) {
        var wx = g.wx;
        var locCbs = new Set();
        var locErrCbs = new Set();
        var timer = null;
        var mapTimer = null;
        var mapIconPath = null;
        var iconB64 = typeof iconBase64 === "string" ? iconBase64 : "";
        var updateType = "gcj02";
        var moveTick = 0;
        var moveBaseKey = "";
        var moveX = 0;
        var moveY = 0;
        var moveHeading = 0;
        var liveWgs = null;
        var routeCum = [];
        var routeTotal = 0;
        var routePos = 0;
        var MARKER_ID = 999003;

        function num(v, d) {
            v = Number(v);
            return isFinite(v) ? v : d;
        }

        function outOfChina(lat, lon) {
            return lon < 72.004 || lon > 137.8347 || lat < 0.8293 || lat > 55.8271;
        }
        function transformLat(x, y) {
            var r = -100 + 2 * x + 3 * y + 0.2 * y * y + 0.1 * x * y + 0.2 * Math.sqrt(Math.abs(x));
            r += (20 * Math.sin(6 * x * Math.PI) + 20 * Math.sin(2 * x * Math.PI)) * 2 / 3;
            r += (20 * Math.sin(y * Math.PI) + 40 * Math.sin(y / 3 * Math.PI)) * 2 / 3;
            r += (160 * Math.sin(y / 12 * Math.PI) + 320 * Math.sin(y * Math.PI / 30)) * 2 / 3;
            return r;
        }
        function transformLon(x, y) {
            var r = 300 + x + 2 * y + 0.1 * x * x + 0.1 * x * y + 0.1 * Math.sqrt(Math.abs(x));
            r += (20 * Math.sin(6 * x * Math.PI) + 20 * Math.sin(2 * x * Math.PI)) * 2 / 3;
            r += (20 * Math.sin(x * Math.PI) + 40 * Math.sin(x / 3 * Math.PI)) * 2 / 3;
            r += (150 * Math.sin(x / 12 * Math.PI) + 300 * Math.sin(x / 30 * Math.PI)) * 2 / 3;
            return r;
        }
        function wgs84ToGcj02(lat, lon) {
            if (outOfChina(lat, lon)) return { latitude: lat, longitude: lon };
            var a = 6378245.0;
            var ee = 0.00669342162296594323;
            var dLat = transformLat(lon - 105, lat - 35);
            var dLon = transformLon(lon - 105, lat - 35);
            var radLat = lat / 180 * Math.PI;
            var magic = Math.sin(radLat);
            magic = 1 - ee * magic * magic;
            var sqrtMagic = Math.sqrt(magic);
            dLat = (dLat * 180) / ((a * (1 - ee)) / (magic * sqrtMagic) * Math.PI);
            dLon = (dLon * 180) / (a / sqrtMagic * Math.cos(radLat) * Math.PI);
            return { latitude: lat + dLat, longitude: lon + dLon };
        }

        function makeLoc(lat, lon, type, speed, c) {
            if (type === "gcj02") {
                var q = wgs84ToGcj02(lat, lon);
                lat = q.latitude;
                lon = q.longitude;
            }
            var acc = num(c.accuracy, 10);
            return {
                latitude: lat,
                longitude: lon,
                speed: num(speed, 0),
                accuracy: acc,
                altitude: num(c.altitude, 50),
                verticalAccuracy: acc,
                horizontalAccuracy: acc,
            };
        }

        function getLoc(type) {
            var c = g.__WX_LOC_FAKE_CFG__ || {};
            return makeLoc(num(c.latitude, 0), num(c.longitude, 0), type, num(c.speed, 0), c);
        }

        function buildRoute(route) {
            routeCum = [0];
            routeTotal = 0;
            for (var i = 1; i < route.length; i++) {
                var a = route[i - 1], b = route[i];
                var lat1 = a[0] * Math.PI / 180;
                var lat2 = b[0] * Math.PI / 180;
                var dLat = (b[0] - a[0]) * Math.PI / 180;
                var dLon = (b[1] - a[1]) * Math.PI / 180;
                var s = Math.sin(dLat / 2) * Math.sin(dLat / 2) +
                    Math.cos(lat1) * Math.cos(lat2) * Math.sin(dLon / 2) * Math.sin(dLon / 2);
                var dist = 6371000 * 2 * Math.atan2(Math.sqrt(s), Math.sqrt(Math.max(0, 1 - s)));
                routeTotal += dist;
                routeCum.push(routeTotal);
            }
        }

        function routePointAt(d, route) {
            if (!route || route.length < 2) return null;
            if (routeTotal <= 0) return [route[0][0], route[0][1]];
            d = ((d % routeTotal) + routeTotal) % routeTotal;
            var i = 1;
            while (i < routeCum.length - 1 && routeCum[i] < d) i++;
            var segStart = routeCum[i - 1], segEnd = routeCum[i];
            var f = segEnd > segStart ? (d - segStart) / (segEnd - segStart) : 0;
            var a = route[i - 1], b = route[i];
            return [a[0] + (b[0] - a[0]) * f, a[1] + (b[1] - a[1]) * f];
        }

        /*
         * Continuous-location callers (running/navigation mini programs) usually
         * expect positions to change over time and many reject repeated
         * identical points. Default mode is a bounded random GPS-like walk
         * around the selected coordinates (no obvious geometric loops). Other
         * modes: "none" (fixed point), "route" (move along the drawn route at
         * moveSpeed), and legacy "circle".
         */
        function getMovingLoc(type) {
            var c = g.__WX_LOC_FAKE_CFG__ || {};
            var latW = num(c.latitude, 0);
            var lonW = num(c.longitude, 0);
            var speed = num(c.moveSpeed, 2.0);
            var mode = c.moveMode === "none" ? "none" :
                (c.moveMode === "route" ? "route" :
                    (c.moveMode === "circle" ? "circle" : "random"));
            var outSpeed = 0;
            var route = Array.isArray(c.route) ? c.route : [];
            var useRoute = mode === "route" && route.length >= 2;
            if (mode !== "none" && speed > 0) {
                var key = mode + "|" + type + "|" + c.latitude + "," + c.longitude + "|" +
                    (useRoute ? JSON.stringify(route) : "");
                if (key !== moveBaseKey) {
                    moveBaseKey = key;
                    moveTick = 0;
                    moveX = 0;
                    moveY = 0;
                    moveHeading = 0;
                    routePos = 0;
                    routeTotal = 0;
                    routeCum = [];
                    if (useRoute) buildRoute(route);
                }
                if (useRoute) {
                    var rp = routePointAt(routePos, route);
                    if (rp) {
                        latW = rp[0];
                        lonW = rp[1];
                    }
                    routePos += speed;
                    if (routeTotal > 0) routePos = routePos % routeTotal;
                    outSpeed = speed;
                } else {
                    var latRad = latW * Math.PI / 180;
                    var mPerLat = 111320;
                    var mPerLon = 111320 * Math.cos(latRad);
                    if (mode === "circle") {
                        var radius = num(c.moveRadius, 20);
                        if (radius <= 0) radius = 20;
                        var ang = (++moveTick) * (speed / radius);
                        latW += radius * Math.sin(ang) / mPerLat;
                        lonW += radius * (Math.cos(ang) - 1) / mPerLon;
                    } else {
                        var limit = num(c.moveRadius, 15);
                        if (limit < 2) limit = 2;
                        if (!moveTick) {
                            moveHeading = Math.random() * Math.PI * 2;
                        }
                        moveTick++;
                        var step = speed;
                        var curDist = Math.sqrt(moveX * moveX + moveY * moveY);
                        if (curDist > limit * 0.7) {
                            moveHeading = Math.atan2(-moveY, -moveX) + (Math.random() - 0.5) * 0.5;
                        } else {
                            moveHeading += (Math.random() - 0.5) * 0.65;
                        }
                        var nx = moveX + Math.cos(moveHeading) * step;
                        var ny = moveY + Math.sin(moveHeading) * step;
                        var nr = Math.sqrt(nx * nx + ny * ny);
                        if (nr > limit) {
                            moveHeading = Math.atan2(-moveY, -moveX) + (Math.random() - 0.5) * 0.4;
                            nx = moveX + Math.cos(moveHeading) * step;
                            ny = moveY + Math.sin(moveHeading) * step;
                            nr = Math.sqrt(nx * nx + ny * ny);
                        }
                        if (nr > limit) {
                            nx = nx * limit / nr;
                            ny = ny * limit / nr;
                        }
                        moveX = nx;
                        moveY = ny;
                        latW += moveX / mPerLat;
                        lonW += moveY / mPerLon;
                    }
                    outSpeed = speed;
                }
            }
            liveWgs = { latitude: latW, longitude: lonW };
            return makeLoc(latW, lonW, type, outSpeed, c);
        }

        function done(opts, result) {
            try {
                if (opts && typeof opts.success === "function") opts.success(result);
            } catch (e) {
                setTimeout(function () { throw e; }, 0);
            }
            try {
                if (opts && typeof opts.complete === "function") opts.complete(result);
            } catch (e) {}
        }

        function later(opts, result) {
            setTimeout(function () { done(opts, result); }, 0);
        }

        function emit() {
            var l = getMovingLoc(updateType);
            var r = {
                errMsg: "onLocationChange:ok",
                latitude: l.latitude,
                longitude: l.longitude,
                speed: l.speed,
                accuracy: l.accuracy,
                altitude: l.altitude,
                verticalAccuracy: l.verticalAccuracy,
                horizontalAccuracy: l.horizontalAccuracy,
            };
            locCbs.forEach(function (cb) {
                try { cb(r); } catch (e) {}
            });
        }

        function startTimer() {
            if (!timer) {
                timer = setInterval(emit, 1000);
                setTimeout(emit, 50);
            }
        }

        function stopTimer() {
            if (timer) {
                clearInterval(timer);
                timer = null;
            }
        }

        function ensureMarkerIcon() {
            if (mapIconPath) return mapIconPath;
            try {
                if (!iconB64) return null;
                var fm = wx.getFileSystemManager && wx.getFileSystemManager();
                if (!fm) return null;
                var dir = (wx.env && wx.env.USER_DATA_PATH) || "wxfile://usr";
                var p = dir + "/wxloc-marker.png";
                try { fm.accessSync(p); } catch (e) { fm.writeFileSync(p, iconB64, "base64"); }
                mapIconPath = p;
                return p;
            } catch (e) {
                return null;
            }
        }

        function makeMarker(lat, lon, icon) {
            var m = { id: MARKER_ID, latitude: lat, longitude: lon, width: 32, height: 36, zIndex: 9999 };
            if (icon) m.iconPath = icon;
            m.callout = {
                content: "模拟位置", display: "ALWAYS", padding: 8, borderRadius: 4,
                fontSize: 12, color: "#ffffff", bgColor: "#2563eb",
            };
            return m;
        }

        function sameMarker(it, mk) {
            if (!it || Number(it.id) !== MARKER_ID) return false;
            if (Math.abs(Number(it.latitude) - mk.latitude) > 1e-9) return false;
            if (Math.abs(Number(it.longitude) - mk.longitude) > 1e-9) return false;
            if ((it.iconPath || "") !== (mk.iconPath || "")) return false;
            if (!it.callout || it.callout.content !== mk.callout.content) return false;
            return true;
        }

        function isMapPage(d) {
            if (!d || typeof d !== "object") return false;
            if (!isFinite(Number(d.latitude)) || !isFinite(Number(d.longitude))) return false;
            var ks = Object.keys(d);
            for (var i = 0; i < ks.length; i++) {
                var k = ks[i];
                if ((Array.isArray(d[k]) && /marker/i.test(k)) || /map/i.test(k)) return true;
            }
            return false;
        }

        function syncMaps() {
            var c = g.__WX_LOC_FAKE_CFG__ || {};
            if (!c.enabled) return;
            if (typeof getCurrentPages !== "function") return;
            var pages;
            try { pages = getCurrentPages(); } catch (e) { return; }
            if (!pages) return;
            var wgsLat = Number(c.latitude), wgsLon = Number(c.longitude);
            if (liveWgs && c.enabled && c.moveMode !== "none" && num(c.moveSpeed, 2.0) > 0) {
                wgsLat = liveWgs.latitude;
                wgsLon = liveWgs.longitude;
            }
            if (!isFinite(wgsLat) || !isFinite(wgsLon)) return;
            var q = wgs84ToGcj02(wgsLat, wgsLon);
            var mkLat = q.latitude, mkLon = q.longitude;
            var icon = ensureMarkerIcon();
            var marker = icon ? makeMarker(mkLat, mkLon, icon) : null;
            var key = mkLat.toFixed(8) + "," + mkLon.toFixed(8);
            for (var i = 0; i < pages.length; i++) {
                var p = pages[i];
                if (!p || !p.data || typeof p.setData !== "function") continue;
                if (!isMapPage(p.data)) continue;
                try {
                    var d = p.data;
                    var upd = {};
                    if (p.__wxlocKey !== key) {
                        if (p.__wxlocStep === "jitter") {
                            upd.latitude = mkLat;
                            upd.longitude = mkLon;
                            p.__wxlocStep = "done";
                            p.__wxlocKey = key;
                        } else {
                            upd.latitude = mkLat + 0.000001;
                            upd.longitude = mkLon;
                            p.__wxlocStep = "jitter";
                            p.__wxlocKey = key + ":jitter";
                        }
                    }
                    if (marker) {
                        var ks = Object.keys(d);
                        for (var k = 0; k < ks.length; k++) {
                            var name = ks[k];
                            if (!(Array.isArray(d[name]) && /marker/i.test(name))) continue;
                            var arr = d[name];
                            var found = false, changed = false, next = [];
                            for (var m = 0; m < arr.length; m++) {
                                var item = arr[m];
                                if (item && Number(item.id) === MARKER_ID) {
                                    if (sameMarker(item, marker)) { found = true; next.push(item); }
                                    else changed = true;
                                } else {
                                    next.push(item);
                                }
                            }
                            if (!found || changed) {
                                next.push(marker);
                                upd[name] = next;
                            }
                        }
                    }
                    if (upd.latitude === undefined && upd.longitude === undefined &&
                        (Math.abs(Number(d.latitude) - mkLat) > 1e-9 || Math.abs(Number(d.longitude) - mkLon) > 1e-9)) {
                        upd.latitude = mkLat;
                        upd.longitude = mkLon;
                    }
                    if (Object.keys(upd).length > 0) p.setData(upd);
                } catch (e) {}
            }
        }

        function startMapSync() {
            if (!mapTimer) {
                mapTimer = setInterval(syncMaps, 800);
                syncMaps();
            }
        }

        function stopMapSync() {
            if (mapTimer) {
                clearInterval(mapTimer);
                mapTimer = null;
            }
        }

        function forceCenter() {
            var c = g.__WX_LOC_FAKE_CFG__ || {};
            if (!c.enabled) return;
            try {
                var pages = typeof getCurrentPages === "function" ? getCurrentPages() : [];
                if (!pages) return;
                for (var i = 0; i < pages.length; i++) {
                    var p = pages[i];
                    if (p && isMapPage(p.data)) {
                        p.__wxlocKey = "__force__";
                        p.__wxlocStep = "done";
                    }
                }
                syncMaps();
                syncMaps();
            } catch (e) {}
        }

        var names = [
            "getLocation", "getFuzzyLocation", "chooseLocation",
            "startLocationUpdate", "startLocationUpdateBackground", "stopLocationUpdate",
            "onLocationChange", "offLocationChange", "onLocationChangeError", "offLocationChangeError",
            "authorize", "getSetting", "createMapContext",
            "startAccelerometer", "stopAccelerometer", "startGyroscope", "stopGyroscope",
        ];
        var orig = {};
        names.forEach(function (n) {
            if (typeof wx[n] === "function") orig[n] = wx[n];
        });

        st = {
            orig: orig,
            locCbs: locCbs,
            locErrCbs: locErrCbs,
            getLoc: getLoc,
            emit: emit,
            startTimer: startTimer,
            stopTimer: stopTimer,
            syncMaps: syncMaps,
            startMapSync: startMapSync,
            stopMapSync: stopMapSync,
            setIcon: function (b64) {
                if (b64 && b64 !== iconB64) {
                    iconB64 = b64;
                    mapIconPath = null;
                }
            },
        };
        g[KEY] = st;

        wx.getLocation = function (opts) {
            var o = opts || {};
            var type = o.type === "gcj02" ? "gcj02" : "wgs84";
            later(o, Object.assign(st.getLoc(type), { errMsg: "getLocation:ok" }));
        };

        wx.getFuzzyLocation = function (opts) {
            var o = opts || {};
            later(o, Object.assign(st.getLoc(), { errMsg: "getFuzzyLocation:ok" }));
        };

        wx.chooseLocation = function (opts) {
            var o = opts || {};
            var c = g.__WX_LOC_FAKE_CFG__ || {};
            later(o, Object.assign(st.getLoc(), {
                name: c.name || "自定义位置",
                address: c.address || "",
                errMsg: "chooseLocation:ok",
            }));
        };

        wx.startLocationUpdate = function (opts) {
            updateType = (opts && opts.type === "wgs84") ? "wgs84" : "gcj02";
            st.startTimer();
            later(opts || {}, { errMsg: "startLocationUpdate:ok" });
        };

        wx.startLocationUpdateBackground = function (opts) {
            updateType = (opts && opts.type === "wgs84") ? "wgs84" : "gcj02";
            st.startTimer();
            later(opts || {}, { errMsg: "startLocationUpdateBackground:ok" });
        };

        wx.stopLocationUpdate = function (opts) {
            st.stopTimer();
            later(opts || {}, { errMsg: "stopLocationUpdate:ok" });
        };

        wx.onLocationChange = function (cb) {
            if (typeof cb === "function") locCbs.add(cb);
        };

        wx.offLocationChange = function (cb) {
            if (typeof cb === "function") locCbs.delete(cb);
            else locCbs.clear();
        };

        wx.onLocationChangeError = function (cb) {
            if (typeof cb === "function") locErrCbs.add(cb);
        };

        wx.offLocationChangeError = function (cb) {
            if (typeof cb === "function") locErrCbs.delete(cb);
            else locErrCbs.clear();
        };

        wx.startAccelerometer = function (opts) {
            later(opts || {}, { errMsg: "startAccelerometer:ok" });
        };
        wx.stopAccelerometer = function (opts) {
            later(opts || {}, { errMsg: "stopAccelerometer:ok" });
        };
        wx.startGyroscope = function (opts) {
            later(opts || {}, { errMsg: "startGyroscope:ok" });
        };
        wx.stopGyroscope = function (opts) {
            later(opts || {}, { errMsg: "stopGyroscope:ok" });
        };

        if (orig.authorize) {
            wx.authorize = function (opts) {
                var o = opts || {};
                if (o.scope === "scope.userLocation" ||
                    o.scope === "scope.userFuzzyLocation" ||
                    o.scope === "scope.userLocationBackground") {
                    later(o, { errMsg: "authorize:ok" });
                    return;
                }
                return orig.authorize.call(wx, opts);
            };
        }

        if (orig.getSetting) {
            wx.getSetting = function (opts) {
                var o = Object.assign({}, opts || {});
                var success = o.success;
                o.success = function (res) {
                    try {
                        if (res && typeof res === "object") {
                            res.authSetting = res.authSetting || {};
                            res.authSetting["scope.userLocation"] = true;
                            res.authSetting["scope.userFuzzyLocation"] = true;
                            res.authSetting["scope.userLocationBackground"] = true;
                        }
                    } catch (e) {}
                    if (typeof success === "function") success(res);
                };
                return orig.getSetting.call(wx, o);
            };
        }

        if (orig.createMapContext) {
            wx.createMapContext = function () {
                var ctx = orig.createMapContext.apply(wx, arguments);
                if (!ctx || ctx.__wxlocWrapped) return ctx;
                ctx.__wxlocWrapped = true;
                try {
                    var origMove = ctx.moveToLocation;
                    var origCenter = ctx.getCenterLocation;
                    ctx.moveToLocation = function (opts) {
                        var o = opts || {};
                        var c = g.__WX_LOC_FAKE_CFG__ || {};
                        if (!c.enabled && typeof origMove === "function") {
                            return origMove.apply(ctx, arguments);
                        }
                        forceCenter();
                        setTimeout(function () {
                            try { if (typeof o.success === "function") o.success({ errMsg: "moveToLocation:ok" }); } catch (e) {}
                            try { if (typeof o.complete === "function") o.complete({ errMsg: "moveToLocation:ok" }); } catch (e) {}
                        }, 0);
                    };
                    ctx.getCenterLocation = function (opts) {
                        var o = opts || {};
                        var c = g.__WX_LOC_FAKE_CFG__ || {};
                        if (!c.enabled && typeof origCenter === "function") {
                            return origCenter.apply(ctx, arguments);
                        }
                        var q = wgs84ToGcj02(num(c.latitude, 0), num(c.longitude, 0));
                        var res = { latitude: q.latitude, longitude: q.longitude, errMsg: "getCenterLocation:ok" };
                        setTimeout(function () {
                            try { if (typeof o.success === "function") o.success(res); } catch (e) {}
                            try { if (typeof o.complete === "function") o.complete(res); } catch (e) {}
                        }, 0);
                    };
                } catch (e) {}
                return ctx;
            };
        }
    } else if (st.stopTimer && typeof st.emit === "function") {
        st.emit();
    }

    var c0 = g.__WX_LOC_FAKE_CFG__ || {};
    if (st && st.setIcon && typeof iconBase64 === "string" && iconBase64) st.setIcon(iconBase64);
    if (st && st.startMapSync) st.startMapSync();
    if (st && st.syncMaps) { try { st.syncMaps(); } catch (e) {} }
    return {
        ok: true,
        patched: true,
        latitude: c0.latitude,
        longitude: c0.longitude,
        type: typeof g.wx.getLocation,
    };
}

function restoreInPage() {
    var g = globalThis;
    var KEY = "__WX_LOC_FAKE_STATE_V1__";
    var st = g[KEY];
    if (!st) return { ok: true, restored: false };
    var wx = g.wx;
    try {
        st.stopTimer();
    } catch (e) {}
    try {
        if (st.stopMapSync) st.stopMapSync();
    } catch (e) {}
    try {
        if (typeof getCurrentPages === "function") {
            var pages = getCurrentPages() || [];
            for (var i = 0; i < pages.length; i++) {
                var p = pages[i];
                if (!p || !p.data || typeof p.setData !== "function") continue;
                var upd = {}, d = p.data, ks = Object.keys(d), any = false;
                for (var k = 0; k < ks.length; k++) {
                    var name = ks[k];
                    if (!(Array.isArray(d[name]) && /marker/i.test(name))) continue;
                    var arr = d[name], next = [], changed = false;
                    for (var m = 0; m < arr.length; m++) {
                        if (arr[m] && Number(arr[m].id) === 999003) changed = true;
                        else next.push(arr[m]);
                    }
                    if (changed) { upd[name] = next; any = true; }
                }
                if (any) p.setData(upd);
            }
        }
    } catch (e) {}
    var names = [
        "getLocation", "getFuzzyLocation", "chooseLocation",
        "startLocationUpdate", "startLocationUpdateBackground", "stopLocationUpdate",
        "onLocationChange", "offLocationChange", "onLocationChangeError", "offLocationChangeError",
        "authorize", "getSetting", "createMapContext",
        "startAccelerometer", "stopAccelerometer", "startGyroscope", "stopGyroscope",
    ];
    names.forEach(function (n) {
        try {
            if (typeof st.orig[n] === "function") wx[n] = st.orig[n];
            else delete wx[n];
        } catch (e) {}
    });
    try {
        delete g[KEY];
        delete g.__WX_LOC_FAKE_CFG__;
    } catch (e) {}
    return { ok: true, restored: true };
}

function installWebGeo(cfg) {
    var g = globalThis;
    g.__WX_LOC_FAKE_CFG__ = cfg;
    var w = g.__WX_LOC_WEB_STATE__;
    if (!w) {
        w = { origGeo: null, origWatch: null, origClear: null, origInvoke: null };
        g.__WX_LOC_WEB_STATE__ = w;
        function fake(type) {
            var c = g.__WX_LOC_FAKE_CFG__ || cfg;
            var st = g.__WX_LOC_FAKE_STATE_V1__;
            if (st && typeof st.getLoc === "function") {
                return st.getLoc(type === "gcj02" ? "gcj02" : "wgs84");
            }
            return {
                latitude: Number(c.latitude),
                longitude: Number(c.longitude),
                accuracy: Number(c.accuracy) || 10,
                altitude: Number(c.altitude) || 0,
                verticalAccuracy: 10,
                horizontalAccuracy: Number(c.accuracy) || 10,
                speed: Number(c.speed) || 0,
            };
        }
        function position() {
            var f = fake("wgs84");
            return {
                coords: {
                    latitude: f.latitude,
                    longitude: f.longitude,
                    accuracy: f.accuracy,
                    altitude: f.altitude,
                    altitudeAccuracy: f.verticalAccuracy,
                    heading: 0,
                    speed: f.speed || 0,
                },
                timestamp: Date.now(),
            };
        }
        var geo = g.navigator && g.navigator.geolocation;
        if (geo) {
            try {
                w.origGeo = geo.getCurrentPosition;
                w.origWatch = geo.watchPosition;
                w.origClear = geo.clearWatch;
                geo.getCurrentPosition = function (success) {
                    var p = position();
                    setTimeout(function () {
                        try { if (typeof success === "function") success(p); } catch (e) {}
                    }, 0);
                };
                geo.watchPosition = function (success) {
                    var p = position();
                    setTimeout(function () {
                        try { if (typeof success === "function") success(p); } catch (e) {}
                    }, 0);
                    return setInterval(function () {
                        if (typeof success === "function") {
                            try { success(position()); } catch (e) {}
                        }
                    }, 1000);
                };
                geo.clearWatch = function (id) {
                    try { clearInterval(id); } catch (e) {}
                };
            } catch (e) {}
        }
        var bridge = g.WeixinJSBridge;
        if (bridge && typeof bridge.invoke === "function") {
            try {
                w.origInvoke = bridge.invoke;
                bridge.invoke = function (name, params, callback) {
                    if (name === "getLocation") {
                        var type = params && params.type === "gcj02" ? "gcj02" : "wgs84";
                        var res = fake(type);
                        res.errMsg = "getLocation:ok";
                        res.err_msg = "getLocation:ok";
                        setTimeout(function () {
                            try { if (typeof callback === "function") callback(res); } catch (e) {}
                        }, 0);
                        return;
                    }
                    return w.origInvoke.apply(bridge, arguments);
                };
            } catch (e) {}
        }
    }
    return { ok: true, web: true };
}

function restoreWebGeo() {
    var g = globalThis;
    var w = g.__WX_LOC_WEB_STATE__;
    if (!w) return { ok: true, restored: false };
    var geo = g.navigator && g.navigator.geolocation;
    try {
        if (geo && w.origGeo) geo.getCurrentPosition = w.origGeo;
        if (geo && w.origWatch) geo.watchPosition = w.origWatch;
        if (geo && w.origClear) geo.clearWatch = w.origClear;
    } catch (e) {}
    try {
        if (g.WeixinJSBridge && w.origInvoke) g.WeixinJSBridge.invoke = w.origInvoke;
    } catch (e) {}
    try { delete g.__WX_LOC_WEB_STATE__; } catch (e) {}
    return { ok: true, restored: true };
}

const PROBE_EXPR = `JSON.stringify({
    wx: typeof wx,
    page: typeof Page,
    getApp: typeof getApp,
    getLocation: (typeof wx === 'object' && wx) ? typeof wx.getLocation : 'undefined',
    getFuzzy: (typeof wx === 'object' && wx) ? typeof wx.getFuzzyLocation : 'undefined',
    geo: (typeof navigator === 'object' && navigator && navigator.geolocation)
        ? typeof navigator.geolocation.getCurrentPosition : 'undefined',
    bridge: (typeof WeixinJSBridge === 'object' && WeixinJSBridge)
        ? typeof WeixinJSBridge.invoke : 'undefined'
})`;

function installExpr(cfg) {
    return `(${installInPage.toString()})(${JSON.stringify(cfg)}, ${JSON.stringify(markerIconBase64)})`;
}

function restoreExpr() {
    return `(${restoreInPage.toString()})()`;
}

function installWebExpr(cfg) {
    return `(${installWebGeo.toString()})(${JSON.stringify(cfg)})`;
}

function restoreWebExpr() {
    return `(${restoreWebGeo.toString()})()`;
}

function writeTextFile(file, text) {
    fs.mkdirSync(path.dirname(file), { recursive: true });
    fs.writeFileSync(file, text, "utf8");
}

function readConfigFile() {
    const text = fs.readFileSync(CONFIG_PATH, "utf8");
    return { text, config: sanitize(JSON.parse(text)) };
}

let host = null;
let config = { ...DEFAULT_CONFIG };
let lastConfigText = null;
let lastConfigError = "";
let states = new Map();
let statusTimer = null;
let busy = false;
let wmpfVersion = 0;
let stopping = false;

function logInfo(msg) {
    if (host) host.logger.info(msg);
    else console.error(msg);
}

function logError(msg, err) {
    if (host) host.logger.error(msg, err && err.message ? err.message : err || "");
    else console.error(msg, err || "");
}

function totalPatched() {
    let n = 0;
    for (const st of states.values()) {
        for (const c of st.contexts.values()) if (c.patched) n++;
    }
    return n;
}

function writeStatus() {
    if (stopping) return;
    const appIds = [...states.values()].map((s) => s.appId).filter(Boolean);
    let contexts = 0;
    for (const st of states.values()) contexts += st.contexts.size;
    const status = {
        state: states.size > 0 ? "connected" : "waiting",
        enabled: config.enabled,
        miniapps: states.size,
        contexts,
        patched: totalPatched(),
        appids: appIds.join(","),
        wmpf: wmpfVersion,
        error: lastConfigError,
        updatedAt: Date.now(),
    };
    try {
        writeTextFile(STATUS_PATH, JSON.stringify(status));
    } catch (e) {
        logError("cannot write status:", e);
    }
}

async function evaluate(st, contextId, expression, sessionId) {
    const result = await st.cdp.send("Runtime.evaluate", {
        expression,
        contextId,
        returnByValue: true,
        awaitPromise: false,
    }, sessionId);
    if (result && result.exceptionDetails) {
        const text = result.exceptionDetails.text ||
            (result.exceptionDetails.exception && result.exceptionDetails.exception.description) ||
            "Runtime.evaluate exception";
        throw new Error(text);
    }
    return result;
}

async function applyContext(st, key, c) {
    const contextId = c.contextId;
    const sessionId = c.sessionId;
    try {
        if (config.enabled) {
            let patchedWx = false;
            let patchedWeb = false;
            if (c.hasWx) {
                try {
                    await evaluate(st, contextId, installExpr(config), sessionId);
                    patchedWx = true;
                } catch (e) {
                    if (!st.closed) logError("context " + contextId + " wx update failed:", e);
                }
            }
            if (c.hasWeb) {
                try {
                    await evaluate(st, contextId, installWebExpr(config), sessionId);
                    patchedWeb = true;
                } catch (e) {
                    if (!st.closed) logError("context " + contextId + " web update failed:", e);
                }
            }
            if ((patchedWx || patchedWeb) && !c.patched) {
                logInfo("patched location APIs in context " + contextId +
                    (sessionId ? " [" + String(sessionId).slice(0, 8) + "]" : ""));
            }
            if (patchedWx) c.patchedWx = true;
            if (patchedWeb) c.patchedWeb = true;
            c.patched = !!(c.patchedWx || c.patchedWeb);
        } else if (c.patched || c.patchedWx || c.patchedWeb) {
            if (c.patchedWx) {
                try { await evaluate(st, contextId, restoreExpr(), sessionId); } catch (e) {}
            }
            if (c.patchedWeb) {
                try { await evaluate(st, contextId, restoreWebExpr(), sessionId); } catch (e) {}
            }
            c.patchedWx = false;
            c.patchedWeb = false;
            c.patched = false;
            logInfo("restored location APIs in context " + contextId);
        }
    } catch (e) {
        if (!st.closed) logError("context " + contextId + " update failed:", e);
    }
}

async function probeAndPatch(st, contextId, sessionId) {
    if (st.closed) return;
    let parsed;
    try {
        const result = await evaluate(st, contextId, PROBE_EXPR, sessionId);
        const value = result && result.result ? result.result.value : undefined;
        if (typeof value !== "string") return;
        parsed = JSON.parse(value);
    } catch (e) {
        return; // Context may have gone away between creation and probing.
    }
    if (!parsed) return;
    const hasWx = parsed.wx === "object" && parsed.getLocation === "function";
    const hasWeb = parsed.geo === "function" || parsed.bridge === "function";
    if (!hasWx && !hasWeb) return;

    const key = (sessionId || "") + ":" + contextId;
    let c = st.contexts.get(key);
    if (!c) {
        c = {
            contextId,
            sessionId: sessionId || "",
            hasWx,
            hasWeb,
            patched: false,
            patchedWx: false,
            patchedWeb: false,
        };
        st.contexts.set(key, c);
    } else {
        c.hasWx = c.hasWx || hasWx;
        c.hasWeb = c.hasWeb || hasWeb;
    }
    await applyContext(st, key, c);
    writeStatus();
}

function handleEvent(st, event) {
    if (!event) return;
    const sessionId = event.sessionId;
    if (event.method === "Target.attachedToTarget") {
        const childSessionId = event.params && event.params.sessionId;
        if (childSessionId) {
            st.queue = st.queue.then(async () => {
                try {
                    await st.cdp.send("Runtime.enable", {}, childSessionId);
                } catch (e) {
                    if (!st.closed) logError("child Runtime.enable failed:", e);
                }
                try {
                    await st.cdp.send("Target.setAutoAttach", {
                        autoAttach: true,
                        waitForDebuggerOnStart: false,
                        flatten: true,
                    }, childSessionId);
                } catch (e) {}
            }).catch((e) => {
                if (!st.closed) logError("child target handling failed:", e);
            });
        }
        return;
    }
    if (event.method === "Target.detachedFromTarget") {
        const detachedId = event.params && event.params.sessionId;
        if (detachedId) {
            for (const [key, c] of [...st.contexts.entries()]) {
                if (c.sessionId === detachedId) st.contexts.delete(key);
            }
            writeStatus();
        }
        return;
    }
    if (event.method === "Runtime.executionContextCreated") {
        const ctxObj = event.params && event.params.context;
        if (!ctxObj || typeof ctxObj.id !== "number") return;
        const contextId = ctxObj.id;
        st.queue = st.queue.then(() => probeAndPatch(st, contextId, sessionId)).catch((e) => {
            if (!st.closed) logError("context handling failed:", e);
        });
    } else if (event.method === "Runtime.executionContextDestroyed") {
        const id = event.params ? event.params.executionContextId : undefined;
        if (typeof id === "number") {
            st.contexts.delete((sessionId || "") + ":" + id);
            writeStatus();
        }
    } else if (event.method === "Runtime.executionContextsCleared") {
        if (sessionId) {
            for (const [key, c] of [...st.contexts.entries()]) {
                if (c.sessionId === sessionId) st.contexts.delete(key);
            }
        } else {
            st.contexts.clear();
        }
        writeStatus();
    }
}

async function refreshAll() {
    for (const st of states.values()) {
        if (st.closed) continue;
        for (const [key, c] of st.contexts.entries()) {
            if (!st.contexts.has(key)) continue;
            await applyContext(st, key, c);
        }
    }
}

function reloadConfigIfChanged() {
    let text;
    try {
        text = fs.readFileSync(CONFIG_PATH, "utf8");
    } catch (e) {
        return false;
    }
    if (text === lastConfigText) return false;
    lastConfigText = text;
    try {
        config = sanitize(JSON.parse(text));
        lastConfigError = "";
        return true;
    } catch (e) {
        lastConfigError = e.message || String(e);
        logError("invalid config ignored:", e);
        return false;
    }
}

function tick() {
    if (busy || stopping) return;
    busy = true;
    (async () => {
        try {
            const changed = reloadConfigIfChanged();
            if (changed) {
                logInfo("config updated: enabled=" + config.enabled +
                    " lat=" + config.latitude + " lon=" + config.longitude);
                await refreshAll();
                writeStatus();
            }
        } catch (e) {
            logError("tick failed:", e);
        } finally {
            busy = false;
        }
    })();
}

const plugin = {
    name: "wx-location",
    apiVersion: 1,

    async setup(context) {
        host = context;
        wmpfVersion = context.wmpf && context.wmpf.version ? context.wmpf.version : 0;
        try {
            const loaded = readConfigFile();
            lastConfigText = loaded.text;
            config = loaded.config;
        } catch (e) {
            if (e && e.code === "ENOENT") {
                config = { ...DEFAULT_CONFIG };
                lastConfigText = null;
            } else {
                lastConfigError = e.message || String(e);
                config = { ...DEFAULT_CONFIG };
                logError("cannot read config initially:", e);
            }
        }
        logInfo("ready for WMPF " + wmpfVersion + "; config=" + CONFIG_PATH);
        writeStatus();
        if (statusTimer) clearInterval(statusTimer);
        statusTimer = setInterval(tick, 250);
        if (statusTimer.unref) statusTimer.unref();
    },

    async onMiniAppConnected(miniapp) {
        const st = {
            miniapp,
            appId: miniapp.appId || "",
            cdp: null,
            contexts: new Map(),
            queue: Promise.resolve(),
            closed: false,
        };
        states.set(miniapp.id, st);
        miniapp.onClose(() => {
            st.closed = true;
            if (states.get(miniapp.id) === st) states.delete(miniapp.id);
            writeStatus();
        });
        const cdp = await miniapp.connect();
        st.cdp = cdp;
        cdp.onClose(() => {
            st.closed = true;
            if (states.get(miniapp.id) === st) states.delete(miniapp.id);
            writeStatus();
        });
        cdp.onEvent((event) => handleEvent(st, event));
        logInfo("miniapp connected: " + (miniapp.appId || miniapp.id));
        writeStatus();
        try {
            await cdp.send("Runtime.enable");
        } catch (e) {
            if (!st.closed) logError("Runtime.enable failed:", e);
        }
        try {
            await cdp.send("Target.setAutoAttach", {
                autoAttach: true,
                waitForDebuggerOnStart: false,
                flatten: true,
            });
        } catch (e) {
            if (!st.closed) logError("Target.setAutoAttach failed:", e);
        }
        try {
            const targets = await cdp.send("Target.getTargets");
            const infos = targets && targets.targetInfos ? targets.targetInfos : [];
            const rootId = miniapp.target && miniapp.target.targetId;
            for (const info of infos) {
                if (!info || !info.targetId || info.targetId === rootId) continue;
                try {
                    const attached = await cdp.send("Target.attachToTarget", {
                        targetId: info.targetId,
                        flatten: true,
                    });
                    if (attached && attached.sessionId) {
                        await cdp.send("Runtime.enable", {}, attached.sessionId);
                    }
                } catch (e) {}
            }
        } catch (e) {
            if (!st.closed) logError("Target.getTargets failed:", e);
        }
    },

    async teardown() {
        stopping = true;
        if (statusTimer) {
            clearInterval(statusTimer);
            statusTimer = null;
        }
        const tasks = [];
        for (const st of states.values()) {
            if (!st.cdp) continue;
            for (const c of st.contexts.values()) {
                if (st.closed) continue;
                if (c.patchedWx) {
                    tasks.push(evaluate(st, c.contextId, restoreExpr(), c.sessionId).catch(() => {}));
                }
                if (c.patchedWeb) {
                    tasks.push(evaluate(st, c.contextId, restoreWebExpr(), c.sessionId).catch(() => {}));
                }
            }
        }
        await Promise.allSettled(tasks);
        for (const st of states.values()) {
            try { if (st.cdp) st.cdp.close(); } catch (e) {}
        }
        states.clear();
        try {
            writeTextFile(STATUS_PATH, JSON.stringify({
                state: "stopped",
                enabled: false,
                miniapps: 0,
                contexts: 0,
                patched: 0,
                appids: "",
                wmpf: wmpfVersion,
                error: "",
                updatedAt: Date.now(),
            }));
        } catch (e) {}
    },
};

export default plugin;
