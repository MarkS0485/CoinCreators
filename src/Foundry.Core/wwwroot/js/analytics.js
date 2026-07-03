/* =========================================================================
 * analytics.js  -  Foundry first-party analytics + session replay collector
 * Single beacon endpoint at /api/analytics/ingest.
 * No third-party calls. Designed to never block the user.
 * Session/visitor ids are server-side HttpOnly cookies (foundry_an_sid /
 * foundry_an_vid)  -  this script never reads or writes them.
 * =======================================================================*/
(function () {
  'use strict';

  if (window.foundryAnalytics) return; // never double-init

  // ---- Config ----------------------------------------------------------
  var FLUSH_INTERVAL_MS = 5000;
  var MAX_BATCH        = 80;
  var INGEST_URL       = '/api/analytics/ingest';

  // ---- State -----------------------------------------------------------
  var queue       = [];
  var pageStarted = Date.now();
  var pageId      = uuid();
  var maxScroll   = 0;
  var clickCount  = 0;
  var keyCount    = 0;
  var sending     = false;

  function uuid() {
    return ([1e7]+-1e3+-4e3+-8e3+-1e11).replace(/[018]/g, function(c){
      var r = (crypto.getRandomValues(new Uint8Array(1))[0] & 15) >> (c/4);
      return (c ^ r).toString(16);
    });
  }

  function push(type, payload) {
    var ev = Object.assign({
      type: type,
      t:    Date.now(),
      path: location.pathname,
    }, payload || {});
    queue.push(ev);
    if (queue.length >= MAX_BATCH) flush();
  }

  function flush(useBeacon) {
    if (sending || queue.length === 0) return;
    var batch = queue.splice(0, queue.length);
    var payload = {
      pageId: pageId,
      url:    location.href,
      ref:    document.referrer || null,
      title:  document.title,
      events: batch,
    };

    if (useBeacon && navigator.sendBeacon) {
      try {
        var blob = new Blob([JSON.stringify(payload)], { type: 'application/json' });
        navigator.sendBeacon(INGEST_URL, blob);
        return;
      } catch (_) { /* fall through to fetch */ }
    }

    sending = true;
    fetch(INGEST_URL, {
      method:      'POST',
      headers:     { 'Content-Type': 'application/json' },
      body:        JSON.stringify(payload),
      credentials: 'same-origin',
      keepalive:   true,
    }).catch(function(){ /* drop */ })
      .finally(function(){ sending = false; });
  }

  // ---- Page view (open / close) ---------------------------------------
  function recordPageOpen() {
    pageStarted = Date.now();
    maxScroll   = scrollPct();
    clickCount  = 0;
    keyCount    = 0;
    pageId      = uuid();

    push('page_view', {
      title:     document.title,
      url:       location.href,
      referrer:  document.referrer,
      screen:    { w: screen.width,         h: screen.height },
      viewport:  { w: innerWidth,           h: innerHeight  },
      tz:        Intl.DateTimeFormat().resolvedOptions().timeZone,
      lang:      navigator.language,
      pixelRatio: window.devicePixelRatio || 1,
    });
  }

  function recordPageClose(isBeacon) {
    var dur = Date.now() - pageStarted;
    push('page_unload', {
      durationMs:   dur,
      scrollMaxPct: maxScroll,
      clickCount:   clickCount,
      keyCount:     keyCount,
    });
    flush(!!isBeacon);
  }

  function scrollPct() {
    var doc = document.documentElement;
    var h   = (doc.scrollHeight || 1) - innerHeight;
    if (h <= 0) return 100;
    return Math.min(100, Math.max(0, Math.round((doc.scrollTop || document.body.scrollTop || 0) / h * 100)));
  }

  // ---- Performance ----------------------------------------------------
  function recordPerformance() {
    if (!performance || !performance.getEntriesByType) return;
    try {
      var nav = performance.getEntriesByType('navigation')[0];
      if (nav) {
        emitPerf('TTFB',                nav.responseStart);
        emitPerf('DOMContentLoaded',    nav.domContentLoadedEventEnd);
        emitPerf('Load',                nav.loadEventEnd);
        emitPerf('DOMInteractive',      nav.domInteractive);
        emitPerf('TransferSize',        nav.transferSize || 0);
      }

      var fcp = performance.getEntriesByType('paint').find(function(p){ return p.name === 'first-contentful-paint'; });
      if (fcp) emitPerf('FCP', fcp.startTime);
    } catch (_) { /* swallow */ }
  }
  function emitPerf(name, value, rating) {
    if (value == null || !isFinite(value)) return;
    push('perf', { metric: name, value: Math.round(value), rating: rating || null });
  }

  // Web Vitals  -  LCP, CLS, INP  -  observed live where supported.
  function observeVitals() {
    safeObserve('largest-contentful-paint', function(list){
      var entries = list.getEntries();
      var last = entries[entries.length - 1];
      if (last) emitPerf('LCP', last.renderTime || last.startTime);
    }, { buffered: true });

    var clsValue = 0;
    safeObserve('layout-shift', function(list){
      list.getEntries().forEach(function(e){ if (!e.hadRecentInput) clsValue += e.value; });
      emitPerf('CLS', Math.round(clsValue * 1000) / 1000);
    }, { buffered: true });

    safeObserve('event', function(list){
      list.getEntries().forEach(function(e){
        if (e.duration > 40) emitPerf('INP', e.duration);
      });
    }, { buffered: true, durationThreshold: 40 });
  }
  function safeObserve(type, cb, opts) {
    try {
      var po = new PerformanceObserver(cb);
      po.observe(Object.assign({ type: type }, opts || {}));
    } catch (_) { /* type unsupported on this browser */ }
  }

  // ---- Errors ---------------------------------------------------------
  window.addEventListener('error', function (e) {
    push('error', {
      source:   'window.onerror',
      message:  (e.message  || '').slice(0, 2000),
      stack:    (e.error && e.error.stack || '').slice(0, 8000),
      fileName: e.filename || null,
      line:     e.lineno   || null,
      column:   e.colno    || null,
      severity: 'error',
    });
  });
  window.addEventListener('unhandledrejection', function (e) {
    var reason = e.reason;
    var msg = '';
    var stack = '';
    if (reason && typeof reason === 'object') {
      msg   = (reason.message || String(reason)).slice(0, 2000);
      stack = (reason.stack || '').slice(0, 8000);
    } else {
      msg = String(reason).slice(0, 2000);
    }
    push('error', { source: 'unhandledrejection', message: msg, stack: stack, severity: 'error' });
  });

  // Wrap console.error / console.warn  -  keep the original behaviour intact.
  ['error', 'warn'].forEach(function (lvl) {
    var orig = console[lvl];
    console[lvl] = function () {
      try {
        var parts = [].slice.call(arguments).map(function (a) {
          if (a instanceof Error) return (a.stack || a.message || String(a));
          if (typeof a === 'string') return a;
          try { return JSON.stringify(a); } catch (_) { return String(a); }
        });
        push('error', {
          source:   'console.' + lvl,
          severity: lvl,
          message:  parts.join(' ').slice(0, 2000),
        });
      } catch (_) {}
      orig.apply(console, arguments);
    };
  });

  // ---- Interaction events --------------------------------------------
  function cssPath(el) {
    if (!(el instanceof Element)) return '';
    var path = [];
    while (el && el.nodeType === 1 && path.length < 5) {
      var seg = el.nodeName.toLowerCase();
      if (el.id) { seg += '#' + el.id; path.unshift(seg); break; }
      var sib = el, n = 1;
      while ((sib = sib.previousElementSibling)) if (sib.nodeName === el.nodeName) n++;
      seg += ':nth-of-type(' + n + ')';
      path.unshift(seg);
      el = el.parentElement;
    }
    return path.join(' > ');
  }

  document.addEventListener('click', function (e) {
    clickCount++;
    var t = e.target;
    if (!(t instanceof Element)) return;
    push('click', {
      tag:      t.tagName,
      id:       t.id || null,
      cls:      t.className && t.className.toString ? t.className.toString().slice(0, 256) : null,
      text:     (t.textContent || '').trim().slice(0, 200),
      sel:      cssPath(t),
      x:        e.clientX,
      y:        e.clientY,
    });
  }, true);

  document.addEventListener('keydown', function () { keyCount++; }, true);

  // Throttled scroll tracking.
  var lastScrollAt = 0;
  document.addEventListener('scroll', function () {
    var pct = scrollPct();
    if (pct > maxScroll) maxScroll = pct;
    var now = Date.now();
    if (now - lastScrollAt < 1000) return;
    lastScrollAt = now;
    push('scroll', { pct: pct, y: window.scrollY|0 });
  }, { passive: true });

  // Throttled mousemove  -  small footprint, useful for replay heatmaps.
  var lastMoveAt = 0;
  document.addEventListener('mousemove', function (e) {
    var now = Date.now();
    if (now - lastMoveAt < 250) return;
    lastMoveAt = now;
    push('mousemove', { x: e.clientX, y: e.clientY });
  }, { passive: true });

  document.addEventListener('visibilitychange', function () {
    push('visibility', { state: document.visibilityState });
    if (document.visibilityState === 'hidden') flush(true);
  });

  window.addEventListener('focus',  function () { push('focus',  {}); });
  window.addEventListener('blur',   function () { push('blur',   {}); flush(); });
  window.addEventListener('online', function () { push('online', {}); });
  window.addEventListener('offline',function () { push('offline',{}); });

  window.addEventListener('resize', function () {
    push('resize', { w: innerWidth, h: innerHeight });
  });

  window.addEventListener('beforeunload', function () { recordPageClose(true); });
  window.addEventListener('pagehide',     function () { recordPageClose(true); });

  // ---- Boot -----------------------------------------------------------
  if (document.readyState === 'complete') {
    recordPageOpen();
    setTimeout(recordPerformance, 50);
  } else {
    window.addEventListener('load', function () {
      recordPageOpen();
      setTimeout(recordPerformance, 50);
    });
  }
  observeVitals();
  setInterval(flush, FLUSH_INTERVAL_MS);

  // Public hook for custom events.
  window.foundryAnalytics = {
    track: function (name, data) { push('custom', { name: name, data: data || null }); },
    flush: flush,
  };
})();
