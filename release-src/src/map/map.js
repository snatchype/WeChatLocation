(function () {
  'use strict';

  if (typeof L === 'undefined') {
    document.getElementById('map').innerHTML =
      '<div class="fatal">地图库加载失败，请确认 runtime\\map 文件夹完整后重试。</div>';
    return;
  }

  var CITIES = [
    { name: '北京', lat: 39.9042, lon: 116.4074 },
    { name: '上海', lat: 31.2304, lon: 121.4737 },
    { name: '广州', lat: 23.1291, lon: 113.2644 },
    { name: '深圳', lat: 22.5431, lon: 114.0579 },
    { name: '杭州', lat: 30.2741, lon: 120.1551 },
    { name: '成都', lat: 30.5728, lon: 104.0668 },
    { name: '西安', lat: 34.3416, lon: 108.9398 },
    { name: '武汉', lat: 30.5928, lon: 114.3055 },
    { name: '南京', lat: 32.0603, lon: 118.7969 },
    { name: '重庆', lat: 29.5630, lon: 106.5516 },
    { name: '天津', lat: 39.0842, lon: 117.2009 },
    { name: '苏州', lat: 31.2990, lon: 120.5853 }
  ];

  var PI = Math.PI;
  var AXIS = 6378245.0;
  var EE = 0.00669342162296594323;

  function outOfChina(lat, lng) {
    return lng < 72.004 || lng > 137.8347 || lat < 0.8293 || lat > 55.8271;
  }

  function transformLat(x, y) {
    var ret = -100.0 + 2.0 * x + 3.0 * y + 0.2 * y * y + 0.1 * x * y + 0.2 * Math.sqrt(Math.abs(x));
    ret += (20.0 * Math.sin(6.0 * x * PI) + 20.0 * Math.sin(2.0 * x * PI)) * 2.0 / 3.0;
    ret += (20.0 * Math.sin(y * PI) + 40.0 * Math.sin(y / 3.0 * PI)) * 2.0 / 3.0;
    ret += (160.0 * Math.sin(y / 12.0 * PI) + 320.0 * Math.sin(y * PI / 30.0)) * 2.0 / 3.0;
    return ret;
  }

  function transformLng(x, y) {
    var ret = 300.0 + x + 2.0 * y + 0.1 * x * x + 0.1 * x * y + 0.1 * Math.sqrt(Math.abs(x));
    ret += (20.0 * Math.sin(6.0 * x * PI) + 20.0 * Math.sin(2.0 * x * PI)) * 2.0 / 3.0;
    ret += (20.0 * Math.sin(x * PI) + 40.0 * Math.sin(x / 3.0 * PI)) * 2.0 / 3.0;
    ret += (150.0 * Math.sin(x / 12.0 * PI) + 300.0 * Math.sin(x / 30.0 * PI)) * 2.0 / 3.0;
    return ret;
  }

  function wgs84ToGcj02(lat, lng) {
    if (outOfChina(lat, lng)) return [lat, lng];
    var dLat = transformLat(lng - 105.0, lat - 35.0);
    var dLng = transformLng(lng - 105.0, lat - 35.0);
    var radLat = lat / 180.0 * PI;
    var magic = Math.sin(radLat);
    magic = 1.0 - EE * magic * magic;
    var sqrtMagic = Math.sqrt(magic);
    dLat = (dLat * 180.0) / ((AXIS * (1.0 - EE)) / (magic * sqrtMagic) * PI);
    dLng = (dLng * 180.0) / (AXIS / sqrtMagic * Math.cos(radLat) * PI);
    return [lat + dLat, lng + dLng];
  }

  function gcj02ToWgs84(lat, lng) {
    if (outOfChina(lat, lng)) return [lat, lng];
    var wLat = lat;
    var wLng = lng;
    for (var i = 0; i < 6; i++) {
      var g = wgs84ToGcj02(wLat, wLng);
      wLat += lat - g[0];
      wLng += lng - g[1];
    }
    return [wLat, wLng];
  }

  function readParam(name, fallback) {
    var m = new RegExp('[?&]' + name + '=([^&]*)').exec(window.location.search);
    if (!m) return fallback;
    return decodeURIComponent(m[1].replace(/\+/g, ' '));
  }

  function readNumberParam(name, fallback) {
    var v = parseFloat(readParam(name, ''));
    return isFinite(v) ? v : fallback;
  }

  function haversine(a, b) {
    var lat1 = a[0] * PI / 180;
    var lat2 = b[0] * PI / 180;
    var dLat = (b[0] - a[0]) * PI / 180;
    var dLon = (b[1] - a[1]) * PI / 180;
    var s = Math.sin(dLat / 2) * Math.sin(dLat / 2) +
      Math.cos(lat1) * Math.cos(lat2) * Math.sin(dLon / 2) * Math.sin(dLon / 2);
    return 6371000 * 2 * Math.atan2(Math.sqrt(s), Math.sqrt(1 - s));
  }

  function routeLength(pts) {
    var total = 0;
    for (var i = 1; i < pts.length; i++) total += haversine(pts[i - 1], pts[i]);
    return total;
  }

  function formatDistance(meters) {
    if (meters >= 1000) return (meters / 1000).toFixed(2) + ' km';
    return Math.round(meters) + ' 米';
  }

  var initLat = readNumberParam('lat', 39.9042);
  var initLon = readNumberParam('lon', 116.4074);
  if (initLat < -90 || initLat > 90) initLat = 39.9042;
  if (initLon < -180 || initLon > 180) initLon = 116.4074;

  var latEl = document.getElementById('latText');
  var lonEl = document.getElementById('lonText');
  var msgEl = document.getElementById('msg');
  var confirmBtn = document.getElementById('confirmBtn');
  var citySelect = document.getElementById('citySelect');
  var drawBtn = document.getElementById('drawBtn');
  var undoBtn = document.getElementById('undoBtn');
  var clearBtn = document.getElementById('clearBtn');
  var saveRouteBtn = document.getElementById('saveRouteBtn');
  var routeInfoEl = document.getElementById('routeInfo');

  var current = { lat: initLat, lon: initLon };
  var route = [];
  var workingRoute = [];
  var drawMode = false;
  var map;
  var marker;
  var routeLayer;
  var tileWarned = false;

  function setMsg(text, cls) {
    msgEl.textContent = text || '';
    msgEl.className = 'msg' + (cls ? ' ' + cls : '');
  }

  function updateCoords() {
    latEl.textContent = current.lat.toFixed(6);
    lonEl.textContent = current.lon.toFixed(6);
  }

  function updateRouteInfo() {
    var pts = drawMode ? workingRoute : route;
    routeInfoEl.textContent = '轨迹: ' + pts.length + ' 点' +
      (pts.length >= 2 ? '，约 ' + formatDistance(routeLength(pts)) : '');
    undoBtn.disabled = !drawMode || workingRoute.length === 0;
    clearBtn.disabled = !drawMode || workingRoute.length === 0;
    saveRouteBtn.disabled = !drawMode || workingRoute.length < 2;
  }

  function redrawRoute() {
    if (!routeLayer) return;
    routeLayer.clearLayers();
    var pts = drawMode ? workingRoute : route;
    if (!pts || pts.length === 0) {
      updateRouteInfo();
      return;
    }
    var latlngs = [];
    for (var i = 0; i < pts.length; i++) {
      var g = wgs84ToGcj02(pts[i][0], pts[i][1]);
      latlngs.push([g[0], g[1]]);
    }
    if (latlngs.length >= 2) {
      L.polyline(latlngs, {
        color: drawMode ? '#ff6b00' : '#1f6feb',
        weight: 5,
        opacity: 0.85
      }).addTo(routeLayer);
    }
    if (drawMode) {
      for (var j = 0; j < latlngs.length; j++) {
        L.circleMarker(latlngs[j], {
          radius: 4,
          color: '#ffffff',
          weight: 2,
          fillColor: '#ff6b00',
          fillOpacity: 1
        }).addTo(routeLayer);
      }
    }
    updateRouteInfo();
  }

  function enterDrawMode() {
    drawMode = true;
    workingRoute = route.map(function (p) { return [p[0], p[1]]; });
    drawBtn.textContent = '退出绘制';
    drawBtn.className = 'active';
    document.getElementById('map').style.cursor = 'crosshair';
    redrawRoute();
    setMsg('绘制模式：依次点击地图添加轨迹点，完成后点「保存轨迹」。', '');
  }

  function exitDrawMode() {
    drawMode = false;
    workingRoute = [];
    drawBtn.textContent = '绘制轨迹';
    drawBtn.className = 'secondary';
    document.getElementById('map').style.cursor = '';
    redrawRoute();
  }

  var icon = L.icon({
    iconUrl: '/map/vendor/leaflet/images/marker-icon.png',
    iconRetinaUrl: '/map/vendor/leaflet/images/marker-icon-2x.png',
    shadowUrl: '/map/vendor/leaflet/images/marker-shadow.png',
    iconSize: [25, 41],
    iconAnchor: [12, 41],
    popupAnchor: [1, -34],
    tooltipAnchor: [16, -28],
    shadowSize: [41, 41]
  });

  try {
    map = L.map('map', { zoomControl: true, attributionControl: true });

    var tiles = L.tileLayer(
      'https://webrd0{s}.is.autonavi.com/appmaptile?lang=zh_cn&size=1&scale=1&style=8&x={x}&y={y}&z={z}',
      {
        subdomains: ['1', '2', '3', '4'],
        minZoom: 3,
        maxZoom: 18,
        attribution: '&copy; <a href="https://www.amap.com/" target="_blank" rel="noopener">高德地图</a>'
      }
    ).addTo(map);

    routeLayer = L.layerGroup().addTo(map);

    tiles.on('tileerror', function () {
      if (!tileWarned) {
        tileWarned = true;
        setMsg('底图瓦片加载失败，请检查网络连接。仍可点击地图选择位置。', 'err');
      }
    });

    var startGcj = wgs84ToGcj02(current.lat, current.lon);
    map.setView([startGcj[0], startGcj[1]], 17);

    marker = L.marker([startGcj[0], startGcj[1]], { icon: icon, draggable: true }).addTo(map);

    marker.on('dragend', function () {
      if (drawMode) return;
      var p = marker.getLatLng();
      var w = gcj02ToWgs84(p.lat, p.lng);
      current.lat = w[0];
      current.lon = w[1];
      updateCoords();
      setMsg('已选择位置，点击「使用此位置」应用到主程序。', '');
    });

    map.on('click', function (e) {
      if (drawMode) {
        var w = gcj02ToWgs84(e.latlng.lat, e.latlng.lng);
        workingRoute.push([w[0], w[1]]);
        redrawRoute();
        setMsg('已添加轨迹点 ' + workingRoute.length + '；可继续点击，或点「保存轨迹」。', '');
        return;
      }
      var w2 = gcj02ToWgs84(e.latlng.lat, e.latlng.lng);
      current.lat = w2[0];
      current.lon = w2[1];
      marker.setLatLng(e.latlng);
      updateCoords();
      setMsg('已选择位置，点击「使用此位置」应用到主程序。', '');
    });

    for (var i = 0; i < CITIES.length; i++) {
      var opt = document.createElement('option');
      opt.value = String(i);
      opt.textContent = CITIES[i].name;
      citySelect.appendChild(opt);
    }

    citySelect.addEventListener('change', function () {
      if (citySelect.value === '') return;
      var city = CITIES[parseInt(citySelect.value, 10)];
      if (!city) return;
      current.lat = city.lat;
      current.lon = city.lon;
      var g = wgs84ToGcj02(city.lat, city.lon);
      marker.setLatLng([g[0], g[1]]);
      map.setView([g[0], g[1]], 12);
      updateCoords();
      setMsg('已跳转到 ' + city.name + '，点击地图可继续选择更精确的位置。', '');
    });

    confirmBtn.addEventListener('click', function () {
      confirmBtn.disabled = true;
      setMsg('正在发送到主程序...', 'pending');
      var body = 'lat=' + encodeURIComponent(current.lat.toFixed(6)) +
        '&lon=' + encodeURIComponent(current.lon.toFixed(6));
      fetch('/select', {
        method: 'POST',
        headers: { 'Content-Type': 'application/x-www-form-urlencoded;charset=UTF-8' },
        body: body
      }).then(function (r) {
        return r.text().then(function (t) {
          if (!r.ok) throw new Error('HTTP ' + r.status + (t ? ' ' + t : ''));
          return t;
        });
      }).then(function () {
        setMsg('已应用位置：' + current.lat.toFixed(6) + ', ' + current.lon.toFixed(6) + '（可继续选点）', 'ok');
        confirmBtn.disabled = false;
      }).catch(function (err) {
        setMsg('发送失败，请确认主程序仍在运行：' + err.message, 'err');
        confirmBtn.disabled = false;
      });
    });

    drawBtn.addEventListener('click', function () {
      if (drawMode) {
        exitDrawMode();
        setMsg('已退出绘制模式，未保存的轨迹点已放弃。', '');
      } else {
        enterDrawMode();
      }
    });

    undoBtn.addEventListener('click', function () {
      if (!drawMode || workingRoute.length === 0) return;
      workingRoute.pop();
      redrawRoute();
      setMsg('已撤销上一个轨迹点。', '');
    });

    clearBtn.addEventListener('click', function () {
      if (!drawMode) return;
      workingRoute = [];
      redrawRoute();
      setMsg('已清空当前轨迹。', '');
    });

    saveRouteBtn.addEventListener('click', function () {
      if (!drawMode || workingRoute.length < 2) return;
      saveRouteBtn.disabled = true;
      setMsg('正在保存轨迹...', 'pending');
      var parts = [];
      for (var k = 0; k < workingRoute.length; k++) {
        parts.push(workingRoute[k][0].toFixed(6) + ',' + workingRoute[k][1].toFixed(6));
      }
      var body = 'route=' + encodeURIComponent(parts.join(';'));
      fetch('/route', {
        method: 'POST',
        headers: { 'Content-Type': 'application/x-www-form-urlencoded;charset=UTF-8' },
        body: body
      }).then(function (r) {
        return r.text().then(function (t) {
          if (!r.ok) throw new Error('HTTP ' + r.status + (t ? ' ' + t : ''));
          return t;
        });
      }).then(function () {
        route = workingRoute.map(function (p) { return [p[0], p[1]]; });
        drawMode = false;
        workingRoute = [];
        drawBtn.textContent = '绘制轨迹';
        drawBtn.className = 'secondary';
        document.getElementById('map').style.cursor = '';
        redrawRoute();
        current.lat = route[0][0];
        current.lon = route[0][1];
        updateCoords();
        var g0 = wgs84ToGcj02(current.lat, current.lon);
        marker.setLatLng([g0[0], g0[1]]);
        setMsg('轨迹已保存并应用到主程序：' + route.length + ' 个点，约 ' + formatDistance(routeLength(route)), 'ok');
      }).catch(function (err) {
        setMsg('保存轨迹失败，请确认主程序仍在运行：' + err.message, 'err');
        updateRouteInfo();
      });
    });

    updateCoords();

    fetch('/route').then(function (r) {
      if (!r.ok) throw new Error('HTTP ' + r.status);
      return r.json();
    }).then(function (data) {
      if (data && Array.isArray(data.route)) {
        route = [];
        for (var n = 0; n < data.route.length; n++) {
          var item = data.route[n];
          if (Array.isArray(item) && item.length >= 2) {
            route.push([Number(item[0]), Number(item[1])]);
          }
        }
      }
      redrawRoute();
      if (readParam('draw', '') === '1') enterDrawMode();
      else setMsg('点击地图选择位置；也可点「绘制轨迹」来绘制跑步路线。', '');
    }).catch(function () {
      redrawRoute();
      if (readParam('draw', '') === '1') enterDrawMode();
      setMsg('点击地图选择位置；也可点「绘制轨迹」来绘制跑步路线。', '');
    });
  } catch (err) {
    document.getElementById('map').innerHTML =
      '<div class="fatal">地图初始化失败：' + String(err && err.message ? err.message : err) + '</div>';
  }
})();
