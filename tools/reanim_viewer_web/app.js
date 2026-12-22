(() => {
  'use strict';

  // ---------------------------------------------------------------------
  // 常量与状态
  // ---------------------------------------------------------------------

  const DEG = Math.PI / 180;
  const MIN_SCALE = 0.004;
  const MAX_SCALE = 48;
  const FIT_MAX_SCALE = 4;
  const STORAGE_KEY = 'pvz-reanim-viewer:last-path:v1';
  const FORMAT_LABEL = { xnb: 'XNB', 'raw-xml': 'raw XML', compiled: 'compiled' };
  const FIELD_KEYS = ['x', 'y', 'kx', 'ky', 'sx', 'sy', 'f', 'a'];

  const EYE_OPEN_SVG = '<svg viewBox="0 0 20 20" width="14" height="14" fill="none" aria-hidden="true"><path d="M2.4 10s2.8-4.7 7.6-4.7S17.6 10 17.6 10s-2.8 4.7-7.6 4.7S2.4 10 2.4 10Z" stroke="currentColor" stroke-width="1.4" stroke-linejoin="round"/><circle cx="10" cy="10" r="2.2" stroke="currentColor" stroke-width="1.4"/></svg>';
  const EYE_OFF_SVG = '<svg viewBox="0 0 20 20" width="14" height="14" fill="none" aria-hidden="true"><path d="M2.4 10s2.8-4.7 7.6-4.7c1.5 0 2.9.5 4 1.2M17.6 10s-2.8 4.7-7.6 4.7c-1.5 0-2.9-.5-4-1.2" stroke="currentColor" stroke-width="1.4" stroke-linejoin="round" stroke-linecap="round"/><path d="m4 4 12 12" stroke="currentColor" stroke-width="1.5" stroke-linecap="round"/></svg>';
  const CHEVRON_SVG = '<svg class="group-chevron" viewBox="0 0 16 16" width="13" height="13" fill="none" aria-hidden="true"><path d="m4 6 4 4 4-4" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"/></svg>';

  const IDS = [
    'sourceBar', 'sourceIndicator', 'sourceName', 'formatBadge', 'sourceMeta', 'watchStatus',
    'btnOpen', 'fileInput', 'btnReload', 'btnDiagnostics', 'diagBadge', 'autoReload',
    'libraryCount', 'librarySearch', 'libraryList',
    'canvasWrap', 'stageCanvas', 'stageEmpty', 'stageSpinner', 'emptyTitle', 'emptySub',
    'stageInfo', 'btnStageDiag', 'btnZoomOut', 'zoomLabel', 'btnZoomIn', 'btnFitAll', 'btnFitFrame',
    'stageCoords', 'toastStack',
    'btnStepBack', 'btnPlay', 'btnStepFwd', 'timeReadout', 'frameReadout', 'timeline',
    'loopToggle', 'interpToggle', 'subpixelToggle', 'boardToggle', 'missingToggle', 'speedSelect', 'fpsReadout',
    'inspectorSection', 'inspectorTrackIndex', 'inspEmpty', 'inspContent', 'inspName', 'inspSub',
    'inspStatus', 'inspStatusDot', 'inspStatusText', 'valX', 'valY', 'valKx', 'valKy', 'valSx', 'valSy',
    'valF', 'valA', 'inspTime', 'inspFrames', 'inspCel', 'inspImage', 'inspMatrix', 'rawDetail',
    'rawBefore', 'rawAfter',
    'trackVisibleCount', 'btnShowAll', 'btnClearSolo', 'trackSearch', 'trackList',
    'dropGlobal', 'diagModal', 'diagBody', 'btnCloseDiag', 'diagSub',
  ];
  const dom = {};
  for (const id of IDS) dom[id] = document.getElementById(id);

  const state = {
    library: null,
    atlas: null,
    def: null,
    source: null,
    diag: null,
    time: 0,
    maxT: 0,
    playing: false,
    loop: true,
    interp: true,
    subpixel: false,
    showBoard: false,
    missingMarkers: true,
    speed: 1,
    zoom: 1,
    panX: 0,
    panY: 0,
    viewW: 0,
    viewH: 0,
    dpr: 1,
    selectedTrack: 0,
    hidden: new Set(),
    solo: new Set(),
    trackFilter: '',
    libraryFilter: '',
    collapsed: new Set(['raw-artifacts']),
    pageImages: new Map(),
    autoReload: true,
    watchTimer: null,
    watchBusy: false,
    watchLastError: null,
    lastMtimeNs: null,
    lastSize: null,
    loadSeq: 0,
    loadingPath: null,
    scrubbing: false,
    scrubWasPlaying: false,
    playRaf: null,
    lastTickTs: 0,
    modalOpen: false,
    renderPending: false,
    fitMode: 'all',
    dropDepth: 0,
  };

  // ---------------------------------------------------------------------
  // 基础工具
  // ---------------------------------------------------------------------

  const clamp = (v, lo, hi) => Math.min(hi, Math.max(lo, v));
  const num = (v) => (typeof v === 'number' && Number.isFinite(v) ? v : Number(v));
  const fmt = (v, digits = 2) => (Number.isFinite(v) ? (Object.is(v, -0) ? 0 : v).toFixed(digits) : '—');
  function fmtCompact(v, digits = 3) {
    if (!Number.isFinite(v)) return '—';
    if (Object.is(v, -0)) return '0';
    const out = parseFloat(v.toFixed(digits));
    return String(out);
  }
  function esc(value) {
    return String(value == null ? '' : value)
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
  }
  function formatBytes(bytes) {
    const n = Number(bytes) || 0;
    if (n < 1024) return `${n} B`;
    if (n < 1024 * 1024) return `${(n / 1024).toFixed(1)} KB`;
    return `${(n / (1024 * 1024)).toFixed(2)} MB`;
  }
  function stripName(name) {
    const lower = String(name || '').toLowerCase();
    for (const suffix of ['.reanim.compiled', '.reanim', '.xnb']) {
      if (lower.endsWith(suffix)) return String(name).slice(0, -suffix.length);
    }
    return String(name || '');
  }
  function sourceLabel(src) {
    if (!src) return '未加载';
    return src.label || stripName(src.name || '重动画');
  }
  function formatLabel(fmtValue) {
    return FORMAT_LABEL[fmtValue] || fmtValue || '—';
  }
  function splitTime(t) {
    const def = state.def;
    if (!def) return { tt: 0, before: 0, after: 0, frac: 0 };
    const maxT = Math.max(0, def.frameCount - 1);
    let tt = clamp(Number.isFinite(t) ? t : 0, 0, maxT);
    if (tt > 0 && tt < maxT && Math.abs(tt - Math.round(tt)) < 1e-7) tt = Math.round(tt);
    const before = Math.min(maxT, Math.max(0, Math.floor(tt)));
    const after = Math.min(maxT, before + 1);
    return { tt, before, after, frac: tt - before };
  }
  function formatRawFrame(frame) {
    if (!frame) return '—';
    const parts = FIELD_KEYS.map((key) => `${key}:${fmtCompact(Number(frame[key]), 3)}`);
    if (frame.i) parts.push(`i:"${frame.i}"`);
    if (frame.font) parts.push(`font:"${frame.font}"`);
    if (frame.text) parts.push(`text:"${frame.text}"`);
    return `{ ${parts.join(', ')} }`;
  }

  async function fetchJSON(url, options) {
    let res;
    try {
      res = await fetch(url, options);
    } catch (err) {
      throw new Error(`无法连接查看器服务器（${err && err.message ? err.message : err}）`);
    }
    let data = null;
    try {
      data = await res.json();
    } catch (_) {
      data = null;
    }
    if (!res.ok || !data || data.ok === false) {
      const msg = data && data.error ? data.error : `HTTP ${res.status} ${res.statusText}`.trim();
      throw new Error(msg);
    }
    return data;
  }

  // ---------------------------------------------------------------------
  // 提示 / 舞台遮罩 / 热重载状态
  // ---------------------------------------------------------------------

  function showToast(message, type = 'info', duration = 3200) {
    const el = document.createElement('div');
    el.className = `toast ${type}`;
    el.textContent = message;
    dom.toastStack.appendChild(el);
    while (dom.toastStack.children.length > 4) dom.toastStack.firstElementChild.remove();
    window.setTimeout(() => {
      el.classList.add('out');
      window.setTimeout(() => el.remove(), 240);
    }, duration);
  }

  function showStageEmpty(isLoading, title, sub, spinner = false) {
    dom.stageEmpty.hidden = false;
    dom.stageEmpty.classList.toggle('is-loading', !!isLoading);
    dom.stageEmpty.classList.toggle('is-error', !isLoading && !!title && /失败|无法|错误|为空|没有/.test(title));
    dom.emptyTitle.textContent = title || '';
    dom.emptySub.textContent = sub || '';
    dom.stageSpinner.hidden = !spinner;
  }
  function hideStageEmpty() {
    dom.stageEmpty.hidden = true;
    dom.stageSpinner.hidden = true;
  }
  function showStageError(title, detail) {
    showStageEmpty(false, title, detail || '', false);
  }

  function setWatchStatus(text, kind = '') {
    if (!text) {
      dom.watchStatus.hidden = true;
      dom.watchStatus.textContent = '';
      dom.watchStatus.className = 'watch-status';
      return;
    }
    dom.watchStatus.hidden = false;
    dom.watchStatus.textContent = text;
    dom.watchStatus.className = `watch-status ${kind}`.trim();
  }

  // ---------------------------------------------------------------------
  // 图集页加载 / 图像解析
  // ---------------------------------------------------------------------

  function onAtlasPageChanged() {
    if (!state.def) return;
    updateDiagnostics();
    renderTrackList();
    updateInspector();
    requestRender();
    if (state.modalOpen) renderDiagnosticsModal();
  }

  function ensurePageLoad(pageKey) {
    if (!state.atlas) return null;
    const meta = state.atlas.pages ? state.atlas.pages[pageKey] : null;
    if (!meta || !meta.available || !meta.url) return null;
    let rec = state.pageImages.get(pageKey);
    if (rec) return rec;
    rec = { status: 'loading', img: new Image(), error: null };
    state.pageImages.set(pageKey, rec);
    rec.img.decoding = 'async';
    rec.img.onload = () => {
      rec.status = 'loaded';
      onAtlasPageChanged();
    };
    rec.img.onerror = () => {
      rec.status = 'error';
      rec.error = '页面图像加载失败';
      onAtlasPageChanged();
    };
    rec.img.src = meta.url;
    return rec;
  }

  function resolveImage(name) {
    const atlas = state.atlas;
    const entry = atlas && atlas.images ? atlas.images[name] : null;
    if (!entry) {
      return { status: 'missing', reason: 'not-in-atlas', detail: 'AtlasResources_480x800.cs 中没有这个图像名', entry: null, meta: null, rec: null };
    }
    const meta = atlas.pages ? atlas.pages[entry.p] : null;
    if (!meta) {
      return { status: 'missing', reason: 'page-unknown', detail: `图像条目指向未定义的图集页 ${entry.p}`, entry, meta: null, rec: null };
    }
    if (!meta.available || !meta.url) {
      return { status: 'missing', reason: 'page-missing', detail: `所在图集页 ${entry.p} 的文件缺失（${meta.file}）`, entry, meta, rec: null };
    }
    const rec = ensurePageLoad(entry.p);
    if (!rec || rec.status === 'loading') {
      return { status: 'pending', reason: 'page-loading', detail: `所在图集页 ${entry.p} 正在加载（${meta.file}）`, entry, meta, rec };
    }
    if (rec.status === 'error') {
      return { status: 'missing', reason: 'page-error', detail: `所在图集页 ${entry.p} 加载失败（${meta.file}）`, entry, meta, rec };
    }
    return { status: 'ok', reason: '', detail: '', entry, meta, rec };
  }

  function preloadReferencedPages(def) {
    if (!def || !state.atlas) return;
    const pages = new Set();
    for (const track of def.tracks) {
      for (const frame of track.frames) {
        if (!frame.i) continue;
        const entry = state.atlas.images[frame.i];
        if (entry) pages.add(entry.p);
      }
    }
    for (const pageKey of pages) ensurePageLoad(pageKey);
  }

  const MISSING_REASON_LABEL = {
    'not-in-atlas': '图集中不存在',
    'page-missing': '图集页缺失',
    'page-error': '图集页加载失败',
    'page-unknown': '未知图集页',
    'page-loading': '图集页加载中',
  };

  // ---------------------------------------------------------------------
  // 诊断
  // ---------------------------------------------------------------------

  function computeDiagnostics() {
    const def = state.def;
    if (!def) {
      return { missing: [], pending: [], okCount: 0, usages: new Map(), warnings: [], pageStats: { pages: 0, available: 0 } };
    }
    const usages = new Map();
    def.tracks.forEach((track, ti) => {
      for (const frame of track.frames) {
        if (!frame.i) continue;
        let usage = usages.get(frame.i);
        if (!usage) {
          usage = { tracks: new Set(), frames: 0 };
          usages.set(frame.i, usage);
        }
        usage.tracks.add(ti);
        usage.frames += 1;
      }
    });
    const missing = [];
    const pending = [];
    let okCount = 0;
    for (const name of [...usages.keys()].sort((a, b) => a.localeCompare(b))) {
      const usage = usages.get(name);
      if (usage.tracks.size === 0) continue;
      const res = resolveImage(name);
      if (res.status === 'ok') okCount += 1;
      else if (res.status === 'pending') pending.push({ name, usage, res });
      else missing.push({ name, usage, res });
    }
    let pages = 0;
    let available = 0;
    if (state.atlas && state.atlas.pages) {
      for (const meta of Object.values(state.atlas.pages)) {
        pages += 1;
        if (meta.available) available += 1;
      }
    }
    return { missing, pending, okCount, usages, warnings: def.warnings || [], pageStats: { pages, available } };
  }

  function updateDiagnostics() {
    const diag = computeDiagnostics();
    state.diag = diag;
    const missingCount = diag.missing.length;
    const warningCount = diag.warnings.length;
    const total = missingCount + warningCount;
    dom.diagBadge.textContent = String(total);
    dom.diagBadge.className = 'badge' + (missingCount > 0 ? ' has-danger' : warningCount > 0 ? ' has-issues' : '');
    if (missingCount > 0) {
      dom.btnStageDiag.hidden = false;
      dom.btnStageDiag.textContent = `缺失图像 ${missingCount}`;
    } else if (diag.pending.length > 0) {
      dom.btnStageDiag.hidden = false;
      dom.btnStageDiag.textContent = `正在加载图集页 ${diag.pending.length}`;
    } else {
      dom.btnStageDiag.hidden = true;
      dom.btnStageDiag.textContent = '';
    }
    if (state.modalOpen) renderDiagnosticsModal();
  }

  function renderDiagnosticsModal() {
    const def = state.def;
    const diag = state.diag || computeDiagnostics();
    if (!def) {
      dom.diagSub.textContent = '尚未加载重动画';
      dom.diagBody.innerHTML = '<div class="diag-empty">请先打开一个 .xnb / raw .reanim / .reanim.compiled 文件。</div>';
      return;
    }
    dom.diagSub.textContent = `${def.trackCount} 轨 · ${def.frameCount} 帧 · ${fmtCompact(def.fps, 3)} fps · ${formatLabel(def.format)}`;
    const missingCount = diag.missing.length;
    const warningCount = diag.warnings.length;
    const totalImages = diag.usages.size;

    const parts = [];
    parts.push('<div class="diag-summary">');
    parts.push(`<div class="diag-stat ${missingCount ? 'bad' : 'good'}"><div class="k">缺失图像</div><div class="v">${missingCount}</div></div>`);
    parts.push(`<div class="diag-stat ${warningCount ? 'warn' : 'good'}"><div class="k">解析警告</div><div class="v">${warningCount}</div></div>`);
    parts.push(`<div class="diag-stat ${totalImages && !missingCount && !diag.pending.length ? 'good' : ''}"><div class="k">已解析引用图像</div><div class="v">${diag.okCount} / ${totalImages}</div></div>`);
    parts.push('</div>');

    if (diag.pending.length) {
      parts.push('<section class="diag-section"><h3>正在加载图集页</h3><div class="diag-empty">还有 ' + diag.pending.length + ' 个引用图像等待图集页解码，稍后会自动更新诊断结果。</div></section>');
    }

    parts.push('<section class="diag-section"><h3>缺失图像（' + missingCount + '）</h3>');
    if (!missingCount) {
      parts.push('<div class="diag-empty ok">当前重动画引用的图像均已从 480×800 图集中解析。</div>');
    } else {
      parts.push('<div class="missing-list">');
      for (const item of diag.missing) {
        const trackNames = [...item.usage.tracks]
          .sort((a, b) => a - b)
          .slice(0, 12)
          .map((ti) => `#${ti} ${def.tracks[ti] ? def.tracks[ti].name : '?'}`);
        const extra = item.usage.tracks.size > 12 ? ` 等 ${item.usage.tracks.size} 条` : '';
        const tracksText = trackNames.join('、') + extra;
        const reasonLabel = MISSING_REASON_LABEL[item.res.reason] || item.res.reason || '无法解析';
        let extraNote = '';
        if (item.res.reason === 'not-in-atlas' && item.name === 'IMAGE_REANIM_ZOMBIESWON') {
          extraNote = '引擎对该名称有本地化特判（Content/images/480x800/en/zombieswon.png）；查看器只解析 480×800 图集条目，因此仍按缺失显示。';
        } else if (item.res.reason === 'not-in-atlas') {
          extraNote = '原版引擎的 ReanimatorTransform 只有少数名称带本地化特判；其余名称在 480×800 图集中确实不存在，无法在不伪造资源的前提下绘制。';
        }
        parts.push(
          '<div class="missing-item">' +
            `<div class="missing-head"><span class="missing-name">${esc(item.name)}</span><span class="missing-reason">${esc(reasonLabel)}</span></div>` +
            `<div class="missing-detail">${esc(item.res.detail)}${extraNote ? ' ' + esc(extraNote) : ''}</div>` +
            `<div class="missing-tracks">引用 ${item.usage.frames} 帧 · 轨道 ${item.usage.tracks.size} 条：${esc(tracksText)}</div>` +
          '</div>'
        );
      }
      parts.push('</div>');
    }
    parts.push('<div class="diag-note">图像位置、列数、尺寸来自 AtlasResources_480x800.cs；每帧按引擎规则取第 0 行的第 (round(f) mod 列数) 格。</div></section>');

    parts.push('<section class="diag-section"><h3>解析警告（' + warningCount + '）</h3>');
    if (!warningCount) {
      parts.push('<div class="diag-empty ok">没有解析警告。</div>');
    } else {
      parts.push('<ul class="diag-warnings">');
      for (const warning of diag.warnings) parts.push(`<li>${esc(warning)}</li>`);
      parts.push('</ul>');
    }
    parts.push('</section>');

    if (state.atlas && state.atlas.pages) {
      const pageEntries = Object.values(state.atlas.pages).sort((a, b) => a.id.localeCompare(b.id));
      parts.push('<section class="diag-section"><h3>480×800 图集页（' + diag.pageStats.available + ' / ' + diag.pageStats.pages + ' 可用）</h3><div class="diag-page-grid">');
      for (const meta of pageEntries) {
        const cls = meta.available ? 'ok' : 'bad';
        parts.push(`<span class="page-pill ${cls}" title="${esc(meta.file)}">${esc(meta.id)} · ${esc(meta.file)}${meta.available ? '' : '（缺失）'}</span>`);
      }
      parts.push('</div><div class="diag-note">缺失标记只针对图集中解析不到的图像；图集页加载失败也计入缺失。文本/字体轨道在查看器中使用浏览器字体近似绘制，不等同于引擎字形。</div></section>');
    }

    parts.push('<section class="diag-section"><h3>关于渲染语义</h3><div class="diag-note">时间轴为线性帧 t∈[0, N−1]，before=⌊t⌋、after=min(before+1, N−1)、frac=t−before。引擎规则：before.f &lt; 0 不绘制；frac &gt; 0 且 after.f = −1 时截断消失帧；图像/字体/文本取自 before 帧；旋转/缩放/位移/透明度（以及预计算的 cos/sin）在插值开启时按 frac 线性插值；alpha 经 (int)(a×255+0.5) 量化为 0 时不绘制。矩阵 [num7, num8, num9, num10] 与引擎 DrawTrack 一致，可选 −0.5 像素偏移复现 PrimitiveBatch 的整数像素对齐。</div></section>');

    dom.diagBody.innerHTML = parts.join('');
  }

  function openDiagnostics() {
    state.modalOpen = true;
    dom.diagModal.hidden = false;
    renderDiagnosticsModal();
    dom.btnCloseDiag.focus({ preventScroll: true });
  }
  function closeDiagnostics() {
    if (!state.modalOpen) return;
    state.modalOpen = false;
    dom.diagModal.hidden = true;
    dom.btnDiagnostics.focus({ preventScroll: true });
  }

  // ---------------------------------------------------------------------
  // 轨道求值（对齐引擎 Reanimation.GetTransformAtTime / DrawTrack）
  // ---------------------------------------------------------------------

  function isUserHidden(index) {
    return state.solo.size > 0 ? !state.solo.has(index) : state.hidden.has(index);
  }

  function frameForTrack(track, index) {
    const frames = track.frames || [];
    const last = Math.max(0, frames.length - 1);
    const clamped = Math.min(last, Math.max(0, index));
    return { frame: frames[clamped] || {}, index: clamped, clamped: clamped !== index };
  }

  function trigFromDegrees(kx, ky) {
    const rx = -(Number(kx) || 0) * DEG;
    const ry = -(Number(ky) || 0) * DEG;
    return {
      cx: Math.cos(rx),
      sxn: Math.sin(rx),
      cy: Math.cos(ry),
      syn: Math.sin(ry),
    };
  }

  function trigForFrame(frame) {
    return trigFromDegrees(Number(frame.kx), Number(frame.ky));
  }

  function matrixFromValues(x, y, sx, sy, trig) {
    const num7 = trig.cx * sx;
    const num8 = -trig.sxn * sx;
    const num9 = trig.syn * sy;
    const num10 = trig.cy * sy;
    const off = state.subpixel ? -0.5 : 0;
    return { a: num7, b: num8, c: num9, d: num10, e: x + off, f: y + off };
  }

  function matrixForRawFrame(frame) {
    const trig = trigForFrame(frame);
    return matrixFromValues(num(frame.x), num(frame.y), num(frame.sx), num(frame.sy), trig);
  }

  function celInfoForEntry(entry, frameValue) {
    const cols = Math.max(1, Math.trunc(Number(entry.cols) || 1));
    const rows = Math.max(1, Math.trunc(Number(entry.rows) || 1));
    const celW = Math.trunc(Number(entry.w) / cols);
    const celH = Math.trunc(Number(entry.h) / rows);
    const raw = Math.trunc(Number(frameValue) + 0.5);
    const col = ((raw % cols) + cols) % cols;
    return {
      cols,
      rows,
      celW,
      celH,
      raw,
      col,
      src: { x: Number(entry.x) + celW * col, y: Number(entry.y), w: celW, h: celH },
    };
  }

  function evaluateTrack(trackIndex, t) {
    const def = state.def;
    if (!def) return null;
    const track = def.tracks[trackIndex];
    if (!track) return null;
    const split = splitTime(t);
    const before = frameForTrack(track, split.before);
    const after = frameForTrack(track, split.after);
    const bf = before.frame;
    const af = after.frame;
    const frac = split.frac;

    const beforeF = num(bf.f);
    const afterF = num(af.f);
    const hiddenBefore = !(beforeF >= 0);
    const hiddenDisappear = !hiddenBefore && frac > 0 && afterF === -1;
    const hidden = hiddenBefore || hiddenDisappear;

    const useInterp = state.interp && frac > 0;
    const mix = (key) => {
      const v0 = num(bf[key]);
      if (!useInterp) return v0;
      const v1 = num(af[key]);
      return v0 + frac * (v1 - v0);
    };
    const x = mix('x');
    const y = mix('y');
    const kx = mix('kx');
    const ky = mix('ky');
    const sx = mix('sx');
    const sy = mix('sy');
    const a = mix('a');

    let trig;
    if (useInterp) {
      const tb = trigForFrame(bf);
      const ta = trigForFrame(af);
      trig = {
        cx: tb.cx + frac * (ta.cx - tb.cx),
        sxn: tb.sxn + frac * (ta.sxn - tb.sxn),
        cy: tb.cy + frac * (ta.cy - tb.cy),
        syn: tb.syn + frac * (ta.syn - tb.syn),
      };
    } else {
      trig = trigForFrame(bf);
    }
    const matrix = matrixFromValues(x, y, sx, sy, trig);

    let alphaByte = 0;
    if (Number.isFinite(a)) {
      const rawAlpha = Math.floor(a * 255 + 0.5);
      alphaByte = clamp(Number.isFinite(rawAlpha) ? rawAlpha : 0, 0, 255);
    }

    const imageName = bf.i ? String(bf.i) : '';
    const fontName = bf.font ? String(bf.font) : '';
    const text = bf.text ? String(bf.text) : '';
    const resolution = imageName ? resolveImage(imageName) : null;
    const isFullscreen = !imageName && !(fontName && text) && track.name === 'fullscreen';

    let kind = 'none';
    if (!hidden && alphaByte > 0) {
      if (imageName) kind = 'image';
      else if (fontName && text) kind = 'text';
      else if (isFullscreen) kind = 'fullscreen';
    }

    let cel = null;
    if (resolution && resolution.entry) cel = celInfoForEntry(resolution.entry, beforeF);

    return {
      trackIndex,
      track,
      trackName: track.name,
      trackFrameCount: track.frames.length,
      tt: split.tt,
      beforeGlobal: split.before,
      afterGlobal: split.after,
      frac,
      before,
      after,
      beforeF,
      afterF,
      hiddenBefore,
      hiddenDisappear,
      hidden,
      useInterp,
      x,
      y,
      kx,
      ky,
      sx,
      sy,
      a,
      trig,
      matrix,
      alphaByte,
      imageName,
      fontName,
      text,
      resolution,
      isFullscreen,
      kind,
      cel,
      userHidden: isUserHidden(trackIndex),
    };
  }

  // ---------------------------------------------------------------------
  // 视图：适配 / 缩放 / 平移
  // ---------------------------------------------------------------------

  function newBounds() {
    return { minX: Infinity, minY: Infinity, maxX: -Infinity, maxY: -Infinity, any: false };
  }
  function boundsAddPoint(b, x, y) {
    if (!Number.isFinite(x) || !Number.isFinite(y)) return;
    b.minX = Math.min(b.minX, x);
    b.maxX = Math.max(b.maxX, x);
    b.minY = Math.min(b.minY, y);
    b.maxY = Math.max(b.maxY, y);
    b.any = true;
  }
  function boundsAddCorners(b, m, w, h) {
    if (!m || !Number.isFinite(w) || !Number.isFinite(h)) return;
    for (const [lx, ly] of [[0, 0], [w, 0], [0, h], [w, h]]) {
      boundsAddPoint(b, m.a * lx + m.c * ly + m.e, m.b * lx + m.d * ly + m.f);
    }
  }
  function boundsAddText(b, m, text) {
    const w = Math.max(28, String(text || '').length * 9);
    const h = 20;
    boundsAddCorners(b, m, w, h);
  }
  function boundsAddBoard(b) {
    for (const [x, y] of [[0, 0], [800, 0], [0, 480], [800, 480]]) boundsAddPoint(b, x, y);
  }
  function boundsFinish(b) {
    if (!b.any) boundsAddBoard(b);
    return b;
  }

  function computeBounds(mode) {
    const b = newBounds();
    const def = state.def;
    if (!def) {
      boundsAddBoard(b);
      return boundsFinish(b);
    }
    const images = state.atlas && state.atlas.images ? state.atlas.images : null;
    if (mode === 'frame') {
      def.tracks.forEach((track, ti) => {
        if (isUserHidden(ti)) return;
        const ev = evaluateTrack(ti, state.time);
        if (!ev || ev.hidden || ev.alphaByte <= 0) return;
        if (ev.kind === 'fullscreen') {
          boundsAddBoard(b);
        } else if (ev.kind === 'image') {
          if (ev.cel && ev.cel.celW > 0 && ev.cel.celH > 0) {
            boundsAddCorners(b, ev.matrix, ev.cel.celW, ev.cel.celH);
          } else {
            for (const [dx, dy] of [[-4, -4], [4, 4]]) boundsAddPoint(b, ev.matrix.e + dx, ev.matrix.f + dy);
          }
        } else if (ev.kind === 'text') {
          boundsAddText(b, ev.matrix, ev.text);
        }
      });
      if (state.showBoard) boundsAddBoard(b);
    } else {
      for (const track of def.tracks) {
        const trackFullscreen = track.name === 'fullscreen';
        for (const frame of track.frames) {
          const f = num(frame.f);
          if (!(f >= 0)) continue;
          const x = num(frame.x);
          const y = num(frame.y);
          if (!Number.isFinite(x) || !Number.isFinite(y)) continue;
          const m = matrixForRawFrame(frame);
          if (frame.i) {
            const entry = images ? images[frame.i] : null;
            if (entry) {
              const cel = celInfoForEntry(entry, f);
              boundsAddCorners(b, m, cel.celW, cel.celH);
            } else {
              for (const [dx, dy] of [[-4, -4], [4, 4]]) boundsAddPoint(b, m.e + dx, m.f + dy);
            }
          } else if (frame.font && frame.text) {
            boundsAddText(b, m, frame.text);
          } else if (trackFullscreen) {
            boundsAddBoard(b);
          }
        }
      }
      if (state.showBoard) boundsAddBoard(b);
    }
    return boundsFinish(b);
  }

  function updateZoomLabel() {
    dom.zoomLabel.textContent = `${Math.round(state.zoom * 100)}%`;
  }

  function fitView(mode = 'all') {
    if (!state.def) {
      state.zoom = 1;
      state.panX = 0;
      state.panY = 0;
      state.fitMode = mode;
      updateZoomLabel();
      requestRender();
      return;
    }
    let W = state.viewW;
    let H = state.viewH;
    if (!W || !H) {
      resizeCanvas();
      W = state.viewW;
      H = state.viewH;
    }
    if (!W || !H) return;
    const bounds = computeBounds(mode === 'frame' ? 'frame' : 'all');
    const pad = 30;
    const bw = Math.max(bounds.maxX - bounds.minX, 1);
    const bh = Math.max(bounds.maxY - bounds.minY, 1);
    let z = Math.min((W - pad * 2) / bw, (H - pad * 2) / bh);
    if (!Number.isFinite(z) || z <= 0) z = 1;
    z = clamp(z, MIN_SCALE, FIT_MAX_SCALE);
    const cx = (bounds.minX + bounds.maxX) / 2;
    const cy = (bounds.minY + bounds.maxY) / 2;
    state.zoom = z;
    state.panX = -cx * z;
    state.panY = -cy * z;
    state.fitMode = mode;
    updateZoomLabel();
    requestRender();
  }

  function zoomAt(factor, clientX, clientY) {
    if (!state.def) return;
    const W = state.viewW;
    const H = state.viewH;
    if (!W || !H) return;
    const rect = dom.stageCanvas.getBoundingClientRect();
    const mx = clientX - rect.left;
    const my = clientY - rect.top;
    const oldZoom = state.zoom;
    const ox = W / 2 + state.panX;
    const oy = H / 2 + state.panY;
    const wx = (mx - ox) / oldZoom;
    const wy = (my - oy) / oldZoom;
    const newZoom = clamp(oldZoom * factor, MIN_SCALE, MAX_SCALE);
    if (newZoom === oldZoom) return;
    const newOx = mx - wx * newZoom;
    const newOy = my - wy * newZoom;
    state.zoom = newZoom;
    state.panX = newOx - W / 2;
    state.panY = newOy - H / 2;
    updateZoomLabel();
    requestRender();
  }

  function resizeCanvas() {
    const wrap = dom.canvasWrap;
    const rect = wrap.getBoundingClientRect();
    const w = Math.max(1, Math.floor(rect.width));
    const h = Math.max(1, Math.floor(rect.height));
    state.viewW = w;
    state.viewH = h;
    state.dpr = Math.min(3, window.devicePixelRatio || 1);
    const cw = Math.max(1, Math.round(w * state.dpr));
    const ch = Math.max(1, Math.round(h * state.dpr));
    const canvas = dom.stageCanvas;
    if (canvas.width !== cw || canvas.height !== ch) {
      canvas.width = cw;
      canvas.height = ch;
    }
    requestRender();
  }

  // ---------------------------------------------------------------------
  // 画布渲染
  // ---------------------------------------------------------------------

  function chooseGridStep(z) {
    const steps = [1, 2, 5, 10, 20, 25, 50, 100, 200, 250, 500, 1000, 2000, 5000, 10000, 20000, 50000];
    for (const s of steps) {
      if (s * z >= 38) return s;
    }
    return steps[steps.length - 1];
  }

  function requestRender() {
    if (state.renderPending) return;
    state.renderPending = true;
    window.requestAnimationFrame(() => {
      state.renderPending = false;
      renderCanvas();
    });
  }

  function drawMissingMarker(ctx, ev, z) {
    const size = 7 / z;
    ctx.save();
    ctx.globalAlpha = Math.max(0.55, Math.min(1, ev.alphaByte / 255));
    ctx.translate(ev.matrix.e, ev.matrix.f);
    ctx.strokeStyle = '#ff7b88';
    ctx.lineWidth = 1.8 / z;
    ctx.lineCap = 'round';
    ctx.beginPath();
    ctx.moveTo(-size, -size);
    ctx.lineTo(size, size);
    ctx.moveTo(size, -size);
    ctx.lineTo(-size, size);
    ctx.stroke();
    ctx.beginPath();
    ctx.arc(0, 0, size * 1.35, 0, Math.PI * 2);
    ctx.globalAlpha *= 0.5;
    ctx.stroke();
    ctx.restore();
  }

  function drawImageEvaluation(ctx, ev, z) {
    const res = ev.resolution;
    if (res && res.status === 'ok' && res.rec && res.rec.img && ev.cel && ev.cel.celW > 0 && ev.cel.celH > 0) {
      ctx.save();
      ctx.globalAlpha = ev.alphaByte / 255;
      ctx.transform(ev.matrix.a, ev.matrix.b, ev.matrix.c, ev.matrix.d, ev.matrix.e, ev.matrix.f);
      ctx.imageSmoothingEnabled = true;
      try {
        ctx.drawImage(res.rec.img, ev.cel.src.x, ev.cel.src.y, ev.cel.src.w, ev.cel.src.h, 0, 0, ev.cel.celW, ev.cel.celH);
      } catch (_) {
        // 单个图像绘制失败不阻断其它轨道。
      }
      ctx.restore();
    } else if (res && res.status === 'missing' && state.missingMarkers) {
      drawMissingMarker(ctx, ev, z);
    }
  }

  function drawFullscreenEvaluation(ctx, ev) {
    ctx.save();
    ctx.globalAlpha = ev.alphaByte / 255;
    ctx.fillStyle = '#ffffff';
    ctx.fillRect(0, 0, 800, 480);
    ctx.restore();
  }

  function drawTextEvaluation(ctx, ev) {
    ctx.save();
    ctx.globalAlpha = ev.alphaByte / 255;
    ctx.fillStyle = '#ffffff';
    ctx.font = '16px "Segoe UI", "Microsoft YaHei UI", "Microsoft YaHei", sans-serif';
    ctx.textAlign = 'center';
    ctx.textBaseline = 'middle';
    ctx.translate(ev.matrix.e, ev.matrix.f);
    ctx.fillText(ev.text, 0, 0);
    ctx.restore();
  }

  function renderCanvas() {
    const canvas = dom.stageCanvas;
    const ctx = canvas.getContext('2d');
    if (!ctx) return;
    const W = state.viewW;
    const H = state.viewH;
    if (!W || !H) return;
    const dpr = state.dpr;
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, W, H);

    const ox = W / 2 + state.panX;
    const oy = H / 2 + state.panY;
    const z = state.zoom;
    const wx0 = (0 - ox) / z;
    const wx1 = (W - ox) / z;
    const wy0 = (0 - oy) / z;
    const wy1 = (H - oy) / z;

    // 网格（CSS 像素空间，1px 线）
    const step = chooseGridStep(z);
    ctx.lineWidth = 1;
    ctx.strokeStyle = 'rgba(158, 211, 178, 0.06)';
    ctx.beginPath();
    let gx = Math.floor(wx0 / step) * step;
    for (let guard = 0; guard < 600 && gx <= wx1; guard += 1, gx += step) {
      const sxp = Math.round(ox + gx * z) + 0.5;
      ctx.moveTo(sxp, 0);
      ctx.lineTo(sxp, H);
    }
    let gy = Math.floor(wy0 / step) * step;
    for (let guard = 0; guard < 600 && gy <= wy1; guard += 1, gy += step) {
      const syp = Math.round(oy + gy * z) + 0.5;
      ctx.moveTo(0, syp);
      ctx.lineTo(W, syp);
    }
    ctx.stroke();

    // 每 5 格的主网格
    const major = step * 5;
    ctx.strokeStyle = 'rgba(158, 211, 178, 0.105)';
    ctx.beginPath();
    gx = Math.floor(wx0 / major) * major;
    for (let guard = 0; guard < 300 && gx <= wx1; guard += 1, gx += major) {
      const sxp = Math.round(ox + gx * z) + 0.5;
      ctx.moveTo(sxp, 0);
      ctx.lineTo(sxp, H);
    }
    gy = Math.floor(wy0 / major) * major;
    for (let guard = 0; guard < 300 && gy <= wy1; guard += 1, gy += major) {
      const syp = Math.round(oy + gy * z) + 0.5;
      ctx.moveTo(0, syp);
      ctx.lineTo(W, syp);
    }
    ctx.stroke();

    // 原点坐标轴
    ctx.strokeStyle = 'rgba(155, 229, 100, 0.22)';
    ctx.beginPath();
    if (0 >= wx0 && 0 <= wx1) {
      const sxp = Math.round(ox) + 0.5;
      ctx.moveTo(sxp, 0);
      ctx.lineTo(sxp, H);
    }
    if (0 >= wy0 && 0 <= wy1) {
      const syp = Math.round(oy) + 0.5;
      ctx.moveTo(0, syp);
      ctx.lineTo(W, syp);
    }
    ctx.stroke();
    if (ox >= -30 && ox <= W + 30 && oy >= -30 && oy <= H + 30) {
      ctx.fillStyle = 'rgba(155, 229, 100, 0.62)';
      ctx.font = '10px "Cascadia Mono", Consolas, monospace';
      ctx.textAlign = 'left';
      ctx.textBaseline = 'bottom';
      ctx.fillText('(0,0)', Math.round(ox) + 4, Math.round(oy) - 3);
    }

    // 可选 800×480 逻辑画板参考框
    if (state.showBoard && state.def) {
      ctx.save();
      ctx.translate(ox, oy);
      ctx.scale(z, z);
      ctx.fillStyle = 'rgba(155, 229, 100, 0.032)';
      ctx.fillRect(0, 0, 800, 480);
      ctx.lineWidth = 1 / z;
      ctx.strokeStyle = 'rgba(155, 229, 100, 0.38)';
      ctx.setLineDash([7 / z, 5 / z]);
      ctx.strokeRect(0, 0, 800, 480);
      ctx.setLineDash([]);
      ctx.restore();
      const bx = ox;
      const by = oy;
      if (bx > -180 && bx < W && by > -6 && by < H + 20) {
        ctx.save();
        ctx.font = '10.5px "Cascadia Mono", Consolas, monospace';
        ctx.textAlign = 'left';
        ctx.textBaseline = 'top';
        const label = '800 × 480 画板';
        const tw = ctx.measureText(label).width;
        ctx.fillStyle = 'rgba(8, 14, 12, 0.65)';
        ctx.fillRect(bx + 4, by + 4, tw + 10, 17);
        ctx.fillStyle = 'rgba(183, 245, 138, 0.85)';
        ctx.fillText(label, bx + 9, by + 8);
        ctx.restore();
      }
    }

    const def = state.def;
    if (def) {
      ctx.save();
      ctx.translate(ox, oy);
      ctx.scale(z, z);
      const tracks = def.tracks;
      for (let i = 0; i < tracks.length; i += 1) {
        if (isUserHidden(i)) continue;
        const ev = evaluateTrack(i, state.time);
        if (!ev || ev.kind === 'none' || ev.alphaByte <= 0) continue;
        if (ev.kind === 'image') drawImageEvaluation(ctx, ev, z);
        else if (ev.kind === 'text') drawTextEvaluation(ctx, ev);
        else if (ev.kind === 'fullscreen') drawFullscreenEvaluation(ctx, ev);
      }
      ctx.restore();
    }
  }

  // ---------------------------------------------------------------------
  // 时间轴 / 播放 / 检查器 / 轨道列表
  // ---------------------------------------------------------------------

  const FORMAT_CHIP = {
    xnb: { text: 'XNB', cls: '' },
    'raw-xml': { text: 'RAW', cls: 'raw' },
    compiled: { text: 'CMP', cls: 'compiled' },
  };

  function updateTimeUI() {
    const def = state.def;
    if (!def) {
      dom.timeReadout.textContent = 't = 0.00 帧';
      dom.frameReadout.textContent = '未加载';
      dom.fpsReadout.textContent = '—';
      dom.timeline.style.setProperty('--pct', '0%');
      return;
    }
    const split = splitTime(state.time);
    const fps = Number(def.fps);
    dom.timeReadout.textContent = `t = ${fmt(split.tt, 2)} 帧` + (Number.isFinite(fps) && fps > 0 ? ` · ${fmt(split.tt / fps, 2)} 秒` : '');
    dom.frameReadout.textContent = `before ${split.before} → after ${split.after} · frac ${fmtCompact(split.frac, 3)}`;
    const maxT = Math.max(0, def.frameCount - 1);
    const pct = maxT > 0 ? clamp(split.tt / maxT, 0, 1) : 0;
    dom.timeline.style.setProperty('--pct', `${(pct * 100).toFixed(2)}%`);
    if (!state.scrubbing) dom.timeline.value = String(split.tt);
    dom.fpsReadout.textContent = `${fmtCompact(fps, 3)} fps · ${fmtCompact(state.speed, 2)}×`;
  }

  function updatePlayButton() {
    const playing = state.playing;
    const playIcon = dom.btnPlay.querySelector('.icon-play');
    const pauseIcon = dom.btnPlay.querySelector('.icon-pause');
    if (playIcon) playIcon.hidden = playing;
    if (pauseIcon) pauseIcon.hidden = !playing;
    dom.btnPlay.setAttribute('aria-label', playing ? '暂停' : '播放');
    dom.btnPlay.title = playing ? '暂停 (空格)' : '播放 (空格)';
  }

  function syncControls() {
    const def = state.def;
    const has = !!def;
    const canPlay = has && def.frameCount > 1;
    dom.timeline.disabled = !canPlay;
    dom.btnPlay.disabled = !canPlay;
    dom.btnStepBack.disabled = !canPlay;
    dom.btnStepFwd.disabled = !canPlay;
    dom.btnReload.disabled = !(state.source && state.source.path && state.source.reloadable);
    dom.timeline.min = '0';
    dom.timeline.max = has ? String(Math.max(0, def.frameCount - 1)) : '1';
    if (!has) dom.timeline.value = '0';
  }

  function playbackFrame(ts) {
    state.playRaf = null;
    if (!state.playing || !state.def) return;
    if (!state.lastTickTs) state.lastTickTs = ts;
    const dt = clamp((ts - state.lastTickTs) / 1000, 0, 0.1);
    state.lastTickTs = ts;
    const def = state.def;
    const maxT = state.maxT;
    if (maxT <= 0) {
      state.time = 0;
      setPlaying(false);
      updateTimeUI();
      updateInspector();
      requestRender();
      return;
    }
    if (!state.loop && state.time >= maxT) {
      state.time = maxT;
      setPlaying(false);
      updateTimeUI();
      updateInspector();
      renderCanvas();
      return;
    }
    let t = state.time + dt * Number(def.fps) * state.speed;
    if (t > maxT) {
      if (state.loop) {
        t = (t - maxT) % maxT;
        if (t < 0) t = 0;
      } else {
        state.time = maxT;
        setPlaying(false);
        updateTimeUI();
        updateInspector();
        renderCanvas();
        return;
      }
    }
    state.time = clamp(t, 0, maxT);
    updateTimeUI();
    updateInspector();
    renderCanvas();
    if (state.playing) state.playRaf = window.requestAnimationFrame(playbackFrame);
  }

  function setPlaying(flag) {
    if (flag && (!state.def || state.def.frameCount <= 1)) flag = false;
    if (flag && !state.loop && state.time >= state.maxT - 1e-9) state.time = 0;
    const was = state.playing;
    state.playing = !!flag;
    updatePlayButton();
    if (state.playing) {
      if (!state.playRaf) {
        state.lastTickTs = 0;
        state.playRaf = window.requestAnimationFrame(playbackFrame);
      }
      if (!was) {
        updateTimeUI();
        updateInspector();
        requestRender();
      }
    } else {
      if (state.playRaf) {
        window.cancelAnimationFrame(state.playRaf);
        state.playRaf = null;
      }
      state.lastTickTs = 0;
    }
  }

  function togglePlay() {
    if (!state.def || state.def.frameCount <= 1) return;
    setPlaying(!state.playing);
  }

  function stepFrame(delta) {
    const def = state.def;
    if (!def) return;
    setPlaying(false);
    const maxT = Math.max(0, def.frameCount - 1);
    let next;
    if (delta > 0) next = Math.floor(state.time + 1e-6) + 1;
    else next = Math.ceil(state.time - 1e-6) - 1;
    state.time = clamp(next, 0, maxT);
    updateTimeUI();
    updateInspector();
    requestRender();
  }

  function beginScrub() {
    if (!state.def || state.def.frameCount <= 1) return;
    state.scrubbing = true;
    state.scrubWasPlaying = state.playing;
    if (state.playing) setPlaying(false);
  }

  function endScrub() {
    if (!state.scrubbing) return;
    state.scrubbing = false;
    const resume = state.scrubWasPlaying;
    state.scrubWasPlaying = false;
    if (resume && state.def && state.def.frameCount > 1 && (state.loop || state.time < state.maxT - 1e-9)) {
      setPlaying(true);
    }
  }

  function onTimelineInput() {
    if (!state.def) return;
    const v = parseFloat(dom.timeline.value);
    if (!Number.isFinite(v)) return;
    state.time = clamp(v, 0, Math.max(0, state.def.frameCount - 1));
    updateTimeUI();
    updateInspector();
    requestRender();
  }

  function updateInspector() {
    const def = state.def;
    if (!def) {
      dom.inspectorTrackIndex.textContent = '';
      dom.inspEmpty.hidden = false;
      dom.inspEmpty.textContent = '加载重动画并选择一条轨道以查看实时变换。';
      dom.inspContent.hidden = true;
      return;
    }
    if (state.selectedTrack < 0 || state.selectedTrack >= def.tracks.length) state.selectedTrack = 0;
    const track = def.tracks[state.selectedTrack];
    const ev = evaluateTrack(state.selectedTrack, state.time);
    if (!track || !ev) {
      dom.inspEmpty.hidden = false;
      dom.inspEmpty.textContent = '此重动画没有可显示的轨道。';
      dom.inspContent.hidden = true;
      dom.inspectorTrackIndex.textContent = '';
      return;
    }
    dom.inspEmpty.hidden = true;
    dom.inspContent.hidden = false;
    dom.inspectorTrackIndex.textContent = `#${state.selectedTrack} / ${def.tracks.length - 1}`;
    dom.inspName.textContent = track.name;
    dom.inspName.title = track.name;
    dom.inspSub.textContent = `轨道 #${state.selectedTrack} · ${track.frames.length} 帧 · ${ev.imageName ? '图像' : ev.isFullscreen ? 'fullscreen' : ev.fontName && ev.text ? '文本' : '无图像'}`;

    let cls = '';
    let statusText = '';
    if (ev.hiddenBefore) {
      cls = 'is-warn';
      statusText = `隐藏：before.f = ${fmtCompact(ev.beforeF, 3)} < 0（引擎跳过该帧）`;
    } else if (ev.hiddenDisappear) {
      cls = 'is-warn';
      statusText = '隐藏：after.f = -1 且 frac > 0（截断消失帧）';
    } else if (ev.alphaByte <= 0) {
      cls = 'is-warn';
      statusText = `不可见：alpha 量化为 ${ev.alphaByte} / 255`;
    } else if (ev.kind === 'image') {
      if (ev.resolution.status === 'missing') {
        cls = 'is-missing';
        statusText = `缺失图像：${ev.imageName}（${MISSING_REASON_LABEL[ev.resolution.reason] || ev.resolution.reason}）`;
      } else if (ev.resolution.status === 'pending') {
        cls = 'is-warn';
        statusText = `图集页加载中：${ev.imageName}${ev.resolution.meta ? `（${ev.resolution.meta.file}）` : ''}`;
      } else {
        cls = 'is-visible';
        statusText = `绘制图像：${ev.imageName} · cel ${ev.cel.raw} → 列 ${ev.cel.col} / ${ev.cel.cols}（${ev.cel.celW}×${ev.cel.celH}）`;
      }
    } else if (ev.isFullscreen) {
      cls = 'is-visible';
      statusText = 'fullscreen 轨道：填充 800×480 画板';
    } else if (ev.kind === 'text') {
      cls = 'is-visible';
      statusText = `近似文本：${ev.text} · 字体 ${ev.fontName}`;
    } else {
      cls = 'is-warn';
      statusText = '不绘制：无图像/文本，且轨道名不是 fullscreen';
    }
    if (ev.userHidden) {
      cls = 'is-warn';
      statusText += ' · 查看器中已隐藏（眼睛/独奏）';
    }
    dom.inspStatus.className = `insp-status ${cls}`.trim();
    dom.inspStatusText.textContent = statusText;

    dom.valX.textContent = fmt(ev.x, 3);
    dom.valY.textContent = fmt(ev.y, 3);
    dom.valKx.textContent = fmt(ev.kx, 2);
    dom.valKy.textContent = fmt(ev.ky, 2);
    dom.valSx.textContent = fmt(ev.sx, 3);
    dom.valSy.textContent = fmt(ev.sy, 3);
    dom.valF.textContent = fmt(ev.beforeF, 3);
    dom.valF.title = `before.f = ${fmtCompact(ev.beforeF, 5)}；cel 取整 (int)(f+0.5) = ${ev.cel ? ev.cel.raw : '—'}`;
    dom.valA.textContent = fmt(ev.a, 3);
    dom.valA.title = `interpolated alpha = ${fmtCompact(ev.a, 5)}；量化 alpha = ${ev.alphaByte} / 255`;

    const maxT = Math.max(0, def.frameCount - 1);
    const pct = maxT > 0 ? clamp(ev.tt / maxT, 0, 1) * 100 : 0;
    const fps = Number(def.fps);
    dom.inspTime.textContent = `${fmt(ev.tt, 2)} / ${maxT} 帧 · ${pct.toFixed(1)}%` + (Number.isFinite(fps) && fps > 0 ? ` · ${fmt(ev.tt / fps, 2)} s` : '');
    const clampNote = ev.before.clamped || ev.after.clamped ? '（轨末复用）' : '';
    dom.inspFrames.textContent = `#${ev.before.index} → #${ev.after.index}${clampNote} · frac ${fmtCompact(ev.frac, 3)}${ev.useInterp ? '' : (state.interp ? ' · 帧点（frac 0）' : ' · 插值关')}`;
    if (ev.cel) {
      dom.inspCel.textContent = `cel ${ev.cel.raw} → 列 ${ev.cel.col}/${ev.cel.cols} · 行 0/${ev.cel.rows} · ${ev.cel.celW}×${ev.cel.celH}`;
    } else {
      dom.inspCel.textContent = '—';
    }
    if (ev.imageName) {
      const suffix = ev.resolution && ev.resolution.status === 'missing' ? '（缺失）' : ev.resolution && ev.resolution.status === 'pending' ? '（加载中）' : '';
      dom.inspImage.textContent = `${ev.imageName}${suffix}`;
    } else if (ev.isFullscreen) {
      dom.inspImage.textContent = 'fullscreen（800×480 填充）';
    } else if (ev.fontName && ev.text) {
      dom.inspImage.textContent = `文本「${ev.text}」· ${ev.fontName}`;
    } else {
      dom.inspImage.textContent = '—';
    }
    const m = ev.matrix;
    dom.inspMatrix.textContent = `[${fmt(m.a, 3)} ${fmt(m.b, 3)} ${fmt(m.c, 3)} ${fmt(m.d, 3)}] · e ${fmt(m.e, 3)}, f ${fmt(m.f, 3)}`;

    dom.rawBefore.textContent = formatRawFrame(ev.before.frame) + (ev.before.clamped ? ' // 轨末复用' : '');
    dom.rawAfter.textContent = formatRawFrame(ev.after.frame) + (ev.after.clamped ? ' // 轨末复用' : '');
  }

  function trackFilterMatches(name) {
    const q = state.trackFilter.trim().toLowerCase();
    return !q || String(name).toLowerCase().includes(q);
  }

  function getFilteredTrackIndices() {
    const def = state.def;
    if (!def) return [];
    const out = [];
    def.tracks.forEach((track, i) => {
      if (trackFilterMatches(track.name)) out.push(i);
    });
    return out;
  }

  function scrollSelectedIntoView() {
    const row = dom.trackList.querySelector('.track-row.selected');
    if (!row) return;
    const list = dom.trackList;
    const top = row.offsetTop;
    const bottom = top + row.offsetHeight;
    if (top < list.scrollTop + 2) list.scrollTop = Math.max(0, top - 4);
    else if (bottom > list.scrollTop + list.clientHeight - 2) list.scrollTop = bottom - list.clientHeight + 4;
  }

  function selectTrack(index) {
    const def = state.def;
    if (!def) return;
    const idx = clamp(index, 0, def.tracks.length - 1);
    if (idx === state.selectedTrack) {
      updateInspector();
      return;
    }
    state.selectedTrack = idx;
    renderTrackList();
    scrollSelectedIntoView();
    updateInspector();
  }

  function moveTrackSelection(delta) {
    const indices = getFilteredTrackIndices();
    if (!indices.length) return;
    let pos = indices.indexOf(state.selectedTrack);
    if (pos < 0) {
      pos = delta > 0 ? 0 : indices.length - 1;
    } else {
      pos = clamp(pos + delta, 0, indices.length - 1);
    }
    selectTrack(indices[pos]);
  }

  function renderTrackList(resetScroll = false) {
    const def = state.def;
    if (!def) {
      dom.trackList.innerHTML = '<div class="track-empty">尚未加载重动画</div>';
      dom.trackVisibleCount.textContent = '';
      return;
    }
    const missingNames = new Set(state.diag ? state.diag.missing.map((m) => m.name) : []);
    const pendingNames = new Set(state.diag ? state.diag.pending.map((m) => m.name) : []);
    const prevScroll = dom.trackList.scrollTop;
    const total = def.tracks.length;
    let visibleCount = 0;
    const rows = [];
    def.tracks.forEach((track, i) => {
      const effHidden = isUserHidden(i);
      if (!effHidden) visibleCount += 1;
      if (!trackFilterMatches(track.name)) return;
      const hiddenOwn = state.hidden.has(i);
      const solo = state.solo.has(i);
      let firstImage = '';
      let hasMissing = false;
      let hasPending = false;
      let hasText = false;
      for (const frame of track.frames) {
        if (frame.i) {
          if (!firstImage) firstImage = frame.i;
          if (missingNames.has(frame.i)) hasMissing = true;
          if (pendingNames.has(frame.i)) hasPending = true;
        } else if (frame.font && frame.text) {
          hasText = true;
        }
      }
      const sub = `${track.frames.length} 帧 · ${firstImage || (hasText ? '文本轨道' : '无图像')}`;
      let flagCls = '';
      let flagTitle = '';
      if (hasMissing) {
        flagCls = 'missing';
        flagTitle = '含缺失图像';
      } else if (hasPending) {
        flagCls = 'text';
        flagTitle = '图集页加载中';
      } else if (hasText) {
        flagCls = 'text';
        flagTitle = '文本轨道（近似绘制）';
      }
      const eyePressed = !hiddenOwn;
      rows.push(
        `<div class="track-row${i === state.selectedTrack ? ' selected' : ''}${effHidden ? ' eff-hidden' : ''}" data-index="${i}" role="button" tabindex="0" title="${esc(track.name)}">` +
          `<button type="button" class="track-eye" data-action="eye" aria-pressed="${eyePressed}" title="${eyePressed ? '隐藏' : '显示'}该轨道">${eyePressed ? EYE_OPEN_SVG : EYE_OFF_SVG}</button>` +
          `<button type="button" class="track-solo${solo ? ' active' : ''}" data-action="solo" aria-pressed="${solo}" title="独奏：只绘制独奏轨道">S</button>` +
          `<span class="track-index">#${i}</span>` +
          `<div class="track-main"><div class="track-name">${esc(track.name)}</div><div class="track-sub">${esc(sub)}</div></div>` +
          `<span class="track-flag${flagCls ? ` ${flagCls}` : ''}"${flagTitle ? ` title="${esc(flagTitle)}"` : ''}></span>` +
        '</div>'
      );
    });
    dom.trackList.innerHTML = rows.length ? rows.join('') : '<div class="track-empty">没有匹配的轨道名</div>';
    dom.trackList.scrollTop = resetScroll ? 0 : prevScroll;
    dom.trackVisibleCount.textContent = `（绘制 ${visibleCount} / ${total}）`;
  }

  // ---------------------------------------------------------------------
  // 应用解析结果 / 数据源栏
  // ---------------------------------------------------------------------

  function updateSourceBar() {
    const src = state.source;
    const def = state.def;
    if (!src || !def) {
      dom.sourceBar.className = 'source-bar';
      dom.sourceName.textContent = '尚未加载重动画';
      dom.sourceName.title = '';
      dom.formatBadge.hidden = true;
      dom.formatBadge.textContent = '—';
      dom.formatBadge.className = 'format-badge';
      dom.sourceMeta.textContent = '';
      dom.sourceMeta.title = '';
      dom.btnReload.disabled = true;
      return;
    }
    dom.sourceBar.className = 'source-bar is-loaded';
    dom.sourceName.textContent = sourceLabel(src);
    dom.sourceName.title = src.path ? `${src.relative || src.name}\n${src.path}` : src.name || '';
    dom.formatBadge.hidden = false;
    dom.formatBadge.textContent = formatLabel(def.format);
    dom.formatBadge.className = `format-badge fmt-${def.format}`;
    const bits = [];
    if (src.relative) bits.push(src.relative);
    bits.push(formatBytes(src.size));
    bits.push(`${def.trackCount} 轨`);
    bits.push(`${def.frameCount} 帧`);
    bits.push(`${fmtCompact(def.fps, 3)} fps`);
    dom.sourceMeta.textContent = bits.join(' · ');
    dom.sourceMeta.title = bits.join(' · ');
    dom.btnReload.disabled = !(src.path && src.reloadable);
  }

  function updateStageInfo() {
    const def = state.def;
    const src = state.source;
    if (!def || !src) {
      dom.stageInfo.textContent = '—';
      dom.stageInfo.title = '';
      return;
    }
    const bits = [
      sourceLabel(src),
      `${def.trackCount} 轨`,
      `${def.frameCount} 帧`,
      `${fmtCompact(def.fps, 3)} fps`,
      formatLabel(def.format),
    ];
    if (def.doScale) bits.push(`坐标 ×${fmtCompact(def.coordScale, 3)}`);
    const text = bits.join(' · ');
    dom.stageInfo.textContent = text;
    dom.stageInfo.title = text;
  }

  function pickInitialTrack(def) {
    for (let i = 0; i < def.tracks.length; i += 1) {
      const track = def.tracks[i];
      if (track.name === 'fullscreen') continue;
      if (track.frames.some((frame) => frame.i || (frame.font && frame.text))) return i;
    }
    return 0;
  }

  function findFirstVisibleTime(def) {
    const maxT = Math.max(0, def.frameCount - 1);
    for (let t = 0; t <= maxT; t += 1) {
      for (const track of def.tracks) {
        if (!track.frames.length) continue;
        const frame = track.frames[Math.min(t, track.frames.length - 1)];
        if (!frame) continue;
        const f = num(frame.f);
        if (!(f >= 0)) continue;
        const a = num(frame.a);
        const alphaByte = Number.isFinite(a) ? clamp(Math.floor(a * 255 + 0.5), 0, 255) : 0;
        if (alphaByte <= 0) continue;
        if (frame.i) return t;
        if (frame.font && frame.text) return t;
        if (track.name === 'fullscreen') return t;
      }
    }
    return 0;
  }

  function applyDefinition(payload, opts = {}) {
    const {
      preserveTime = false,
      preserveSelection = false,
      preserveFlags = false,
      preservePlaying = false,
    } = opts;
    const oldDef = state.def;
    const oldMax = oldDef ? Math.max(0, oldDef.frameCount - 1) : 0;
    const oldFrac = oldDef && oldMax > 0 ? clamp(state.time / oldMax, 0, 1) : 0;
    const oldSelName = preserveSelection && oldDef && oldDef.tracks[state.selectedTrack] ? oldDef.tracks[state.selectedTrack].name : null;
    const oldHiddenNames = preserveFlags && oldDef
      ? [...state.hidden].map((i) => oldDef.tracks[i] && oldDef.tracks[i].name).filter(Boolean)
      : [];
    const oldSoloNames = preserveFlags && oldDef
      ? [...state.solo].map((i) => oldDef.tracks[i] && oldDef.tracks[i].name).filter(Boolean)
      : [];
    const wasPlaying = state.playing;
    setPlaying(false);

    const def = payload.def;
    const source = payload.source;
    state.def = def;
    state.source = source;
    state.maxT = Math.max(0, def.frameCount - 1);
    state.lastMtimeNs = source.mtimeNs;
    state.lastSize = source.size;
    state.time = preserveTime && oldDef ? oldFrac * state.maxT : findFirstVisibleTime(def);

    state.hidden = new Set();
    state.solo = new Set();
    if (preserveFlags && oldDef) {
      const hiddenSet = new Set(oldHiddenNames);
      const soloSet = new Set(oldSoloNames);
      def.tracks.forEach((tr, i) => {
        if (hiddenSet.has(tr.name)) state.hidden.add(i);
        if (soloSet.has(tr.name)) state.solo.add(i);
      });
    }
    if (preserveSelection && oldSelName) {
      const idx = def.tracks.findIndex((tr) => tr.name === oldSelName);
      state.selectedTrack = idx >= 0 ? idx : clamp(state.selectedTrack, 0, def.tracks.length - 1);
    } else {
      state.selectedTrack = pickInitialTrack(def);
    }

    try {
      if (source && source.path) window.localStorage.setItem(STORAGE_KEY, source.path);
    } catch (_) {
      // localStorage 不可用时忽略。
    }
    const libEntry = source && source.path ? findLibraryEntryByPath(source.path) : null;
    if (libEntry) state.collapsed.delete(libEntry.group.id);

    state.fitMode = 'all';
    state.zoom = 1;
    state.panX = 0;
    state.panY = 0;
    preloadReferencedPages(def);
    updateSourceBar();
    updateStageInfo();
    syncControls();
    updateDiagnostics();
    renderTrackList(true);
    updateTimeUI();
    updateInspector();
    updateZoomLabel();
    fitView('all');
    renderLibrary();
    if (preservePlaying && wasPlaying) setPlaying(true);
  }

  // ---------------------------------------------------------------------
  // 资源库
  // ---------------------------------------------------------------------

  function findLibraryEntryByPath(path) {
    if (!state.library || !path) return null;
    for (const group of state.library.groups) {
      for (const file of group.files) {
        if (file.path === path) return { group, file };
      }
    }
    return null;
  }

  function findLibraryEntryByName(name) {
    if (!state.library || !name) return null;
    const lower = String(name).toLowerCase();
    for (const group of state.library.groups) {
      for (const file of group.files) {
        if (
          file.path.toLowerCase() === lower ||
          String(file.relative || '').toLowerCase() === lower ||
          file.name.toLowerCase() === lower ||
          String(file.label || '').toLowerCase() === lower
        ) {
          return { group, file };
        }
      }
    }
    return null;
  }

  function renderLibrary() {
    const lib = state.library;
    if (!lib || !Array.isArray(lib.groups)) {
      dom.libraryCount.textContent = '—';
      dom.libraryList.innerHTML = '';
      return;
    }
    const tokens = state.libraryFilter.trim().toLowerCase().split(/\s+/).filter(Boolean);
    let total = 0;
    let shown = 0;
    const html = [];
    for (const group of lib.groups) {
      total += group.files.length;
      const matched = tokens.length
        ? group.files.filter((file) => {
            const hay = [file.label, file.name, file.relative, formatLabel(file.format), group.title, group.dir]
              .join(' ')
              .toLowerCase();
            return tokens.every((tok) => hay.includes(tok));
          })
        : group.files;
      if (tokens.length && !matched.length) continue;
      shown += matched.length;
      const collapsed = !tokens.length && state.collapsed.has(group.id);
      const filesHtml = matched
        .map((file) => {
          const active = !!(state.source && state.source.path && state.source.path === file.path);
          const loading = state.loadingPath === file.path;
          const chip = FORMAT_CHIP[file.format] || { text: String(file.format || '?').toUpperCase(), cls: '' };
          return (
            `<button type="button" class="library-file${active ? ' active' : ''}${loading ? ' loading' : ''}" data-path="${esc(file.path)}" title="${esc(file.relative)}">` +
              `<span class="file-label">${esc(file.label)}</span>` +
              `<span class="fmt-chip${chip.cls ? ` ${chip.cls}` : ''}">${esc(chip.text)}</span>` +
              `<span class="file-size">${esc(formatBytes(file.size))}</span>` +
            '</button>'
          );
        })
        .join('');
      html.push(
        `<div class="library-group${collapsed ? ' collapsed' : ''}" data-group="${esc(group.id)}">` +
          `<button type="button" class="group-head" data-action="toggle-group" data-group="${esc(group.id)}" title="展开 / 折叠">` +
            `${CHEVRON_SVG}<span class="group-title">${esc(group.title)}</span>` +
            `<span class="group-count">${matched.length}${tokens.length ? `/${group.files.length}` : ''}</span>` +
          '</button>' +
          '<div class="group-body">' +
            `<div class="group-dir" title="${esc(group.dir)}">${esc(group.dir)}</div>` +
            (filesHtml || '<div class="library-empty">没有匹配文件</div>') +
          '</div>' +
        '</div>'
      );
    }
    if (!html.length) html.push('<div class="library-empty">没有匹配的文件</div>');
    dom.libraryList.innerHTML = html.join('');
    dom.libraryCount.textContent = tokens.length ? `匹配 ${shown} / ${total}` : `${total} 个文件 · ${lib.groups.length} 组`;
  }

  function pickInitialFile() {
    if (!state.library) return null;
    const groups = state.library.groups.filter((g) => g.files.length);
    if (!groups.length) return null;
    const params = new URLSearchParams(window.location.search);
    const wanted = params.get('file');
    if (wanted) {
      const hit = findLibraryEntryByName(wanted);
      if (hit) {
        state.collapsed.delete(hit.group.id);
        return hit;
      }
    }
    let last = null;
    try {
      last = window.localStorage.getItem(STORAGE_KEY);
    } catch (_) {
      last = null;
    }
    if (last) {
      const hit = findLibraryEntryByPath(last) || findLibraryEntryByName(last);
      if (hit) {
        state.collapsed.delete(hit.group.id);
        return hit;
      }
    }
    for (const name of ['PeaShooter.xnb', 'Zombie.xnb', 'Sun.xnb']) {
      const hit = findLibraryEntryByName(name);
      if (hit) return hit;
    }
    const xnbGroup = groups.find((g) => g.id === 'xnb');
    if (xnbGroup) return { group: xnbGroup, file: xnbGroup.files[0] };
    return { group: groups[0], file: groups[0].files[0] };
  }

  // ---------------------------------------------------------------------
  // 加载 / 上传 / 热重载监视
  // ---------------------------------------------------------------------

  function stopWatching() {
    if (state.watchTimer) {
      window.clearTimeout(state.watchTimer);
      state.watchTimer = null;
    }
  }

  function startWatching() {
    stopWatching();
    const src = state.source;
    if (!src || !src.path || !src.reloadable) {
      setWatchStatus('');
      return;
    }
    if (!state.autoReload) {
      setWatchStatus('热重载：已暂停', 'warn');
      return;
    }
    state.watchLastError = null;
    state.lastMtimeNs = src.mtimeNs;
    state.lastSize = src.size;
    setWatchStatus('热重载：监视中', 'live');
    const path = src.path;

    const schedule = () => {
      if (!state.source || state.source.path !== path || !state.autoReload) return;
      stopWatching();
      state.watchTimer = window.setTimeout(poll, 700);
    };

    const poll = async () => {
      state.watchTimer = null;
      if (!state.source || state.source.path !== path || !state.autoReload) return;
      if (state.watchBusy) {
        schedule();
        return;
      }
      state.watchBusy = true;
      let again = true;
      try {
        const res = await fetchJSON(`/api/watch?path=${encodeURIComponent(path)}`);
        if (!state.source || state.source.path !== path || !state.autoReload) {
          again = false;
          return;
        }
        if (res.mtimeNs !== state.lastMtimeNs || res.size !== state.lastSize) {
          const ok = await loadPath(path, {
            preserveTime: true,
            preserveSelection: true,
            preserveFlags: true,
            hot: true,
          });
          if (ok) {
            state.watchLastError = null;
            if (state.source && state.source.path === path) {
              setWatchStatus('热重载：监视中', 'live');
              showToast(`已热重载 ${sourceLabel(state.source)}`, 'success', 2200);
            }
          }
        } else if (state.source && state.source.path === path) {
          state.watchLastError = null;
          setWatchStatus('热重载：监视中', 'live');
        }
      } catch (err) {
        if (!state.source || state.source.path !== path || !state.autoReload) {
          again = false;
          return;
        }
        const msg = err && err.message ? err.message : String(err);
        const now = Date.now();
        if (!state.watchLastError || state.watchLastError.msg !== msg || now - state.watchLastError.ts > 5000) {
          state.watchLastError = { msg, ts: now };
          showToast(`监视失败：${msg}`, 'warn', 3200);
        }
        setWatchStatus('热重载：监视失败', 'warn');
      } finally {
        state.watchBusy = false;
        if (again && state.autoReload && state.source && state.source.path === path) schedule();
      }
    };

    schedule();
  }

  async function loadPath(path, opts = {}) {
    const {
      preserveTime = false,
      preserveSelection = false,
      preserveFlags = false,
      hot = false,
      manual = false,
    } = opts;
    const seq = ++state.loadSeq;
    state.loadingPath = path;
    if (!hot) renderLibrary();
    if (!state.def) {
      const fileName = String(path).split(/[\\/]/).pop() || path;
      showStageEmpty(true, `正在加载 ${stripName(fileName)}…`, '解析重动画并准备图集页', true);
    }
    try {
      const res = await fetchJSON(`/api/load?path=${encodeURIComponent(path)}`);
      if (seq !== state.loadSeq) return false;
      state.loadingPath = null;
      hideStageEmpty();
      applyDefinition(res, {
        preserveTime,
        preserveSelection,
        preserveFlags,
        preservePlaying: preserveTime,
      });
      if (!hot) startWatching();
      if (manual) showToast(`已重新载入 ${res.source.name}`, 'success', 2400);
      return true;
    } catch (err) {
      if (seq !== state.loadSeq) return false;
      state.loadingPath = null;
      renderLibrary();
      const msg = err && err.message ? err.message : String(err);
      if (!state.def) {
        showStageError(
          '无法加载重动画',
          `${msg}。请确认文件是 XNB v5 / raw .reanim XML / .reanim.compiled，且位于服务器允许的资源库目录中。`
        );
        dom.sourceBar.className = 'source-bar is-error';
        dom.sourceName.textContent = '加载失败';
        dom.sourceName.title = path;
        dom.formatBadge.hidden = true;
        dom.sourceMeta.textContent = '';
      } else if (hot) {
        const now = Date.now();
        if (!state.watchLastError || state.watchLastError.msg !== msg || now - state.watchLastError.ts > 5000) {
          state.watchLastError = { msg, ts: now };
          showToast(`热重载失败：${msg}`, 'error', 4200);
        }
      } else {
        showToast(`加载失败：${msg}`, 'error', 5200);
      }
      if (hot) setWatchStatus('热重载：失败，重试中', 'warn');
      return false;
    }
  }

  async function uploadFile(file) {
    if (!file) return;
    const seq = ++state.loadSeq;
    stopWatching();
    if (!state.def) {
      showStageEmpty(true, `正在解析 ${file.name}…`, '上传到本地查看器服务器并解析', true);
    }
    try {
      const res = await fetchJSON(`/api/parse?name=${encodeURIComponent(file.name)}`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/octet-stream' },
        body: file,
      });
      if (seq !== state.loadSeq) return;
      hideStageEmpty();
      applyDefinition(res, {});
      startWatching();
      showToast(`已加载上传文件：${file.name}`, 'success', 2600);
    } catch (err) {
      if (seq !== state.loadSeq) return;
      const msg = err && err.message ? err.message : String(err);
      if (!state.def) {
        showStageError('无法解析上传文件', `${msg}。支持 XNB v5、raw .reanim XML 和 .reanim.compiled。`);
        dom.sourceBar.className = 'source-bar is-error';
        dom.sourceName.textContent = file.name;
        dom.sourceName.title = file.name;
        dom.formatBadge.hidden = true;
        dom.sourceMeta.textContent = '';
      } else {
        showToast(`解析失败：${msg}`, 'error', 5200);
      }
      startWatching();
    }
  }

  function handleFileList(files) {
    if (!files || !files.length) return;
    if (files.length > 1) showToast('一次只加载一个文件，已选择第一个', 'info', 2400);
    uploadFile(files[0]);
  }

  // ---------------------------------------------------------------------
  // 事件绑定
  // ---------------------------------------------------------------------

  function bindEvents() {
    // 顶栏
    dom.btnOpen.addEventListener('click', () => dom.fileInput.click());
    dom.fileInput.addEventListener('change', () => {
      const file = dom.fileInput.files && dom.fileInput.files[0];
      dom.fileInput.value = '';
      if (file) uploadFile(file);
    });
    dom.btnReload.addEventListener('click', () => {
      if (!state.source || !state.source.path || !state.source.reloadable) return;
      loadPath(state.source.path, {
        preserveTime: true,
        preserveSelection: true,
        preserveFlags: true,
        manual: true,
      });
    });
    dom.btnDiagnostics.addEventListener('click', openDiagnostics);
    dom.btnStageDiag.addEventListener('click', openDiagnostics);
    dom.btnCloseDiag.addEventListener('click', closeDiagnostics);
    dom.diagModal.addEventListener('click', (e) => {
      if (e.target === dom.diagModal) closeDiagnostics();
    });
    dom.autoReload.addEventListener('change', () => {
      state.autoReload = dom.autoReload.checked;
      if (state.autoReload) {
        startWatching();
        showToast('已开启热重载', 'info', 1800);
      } else {
        stopWatching();
        if (state.source && state.source.path) setWatchStatus('热重载：已暂停', 'warn');
        showToast('已暂停热重载', 'info', 1800);
      }
    });

    // 资源库
    dom.librarySearch.addEventListener('input', () => {
      state.libraryFilter = dom.librarySearch.value;
      renderLibrary();
    });
    dom.librarySearch.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') {
        e.preventDefault();
        const first = dom.libraryList.querySelector('.library-file');
        if (first) first.click();
      } else if (e.key === 'Escape') {
        e.stopPropagation();
        dom.librarySearch.value = '';
        state.libraryFilter = '';
        renderLibrary();
        dom.librarySearch.blur();
      }
    });
    dom.libraryList.addEventListener('click', (e) => {
      const toggle = e.target.closest('[data-action="toggle-group"]');
      if (toggle) {
        if (state.libraryFilter.trim()) return;
        const id = toggle.dataset.group;
        if (state.collapsed.has(id)) state.collapsed.delete(id);
        else state.collapsed.add(id);
        renderLibrary();
        return;
      }
      const fileBtn = e.target.closest('.library-file');
      if (!fileBtn) return;
      const path = fileBtn.dataset.path;
      if (!path || state.loadingPath === path) return;
      loadPath(path);
    });

    // 舞台交互
    const canvas = dom.stageCanvas;
    let drag = null;
    canvas.addEventListener('pointerdown', (e) => {
      if (e.button !== 0 || !state.def) return;
      canvas.focus({ preventScroll: true });
      drag = { id: e.pointerId, x: e.clientX, y: e.clientY, panX: state.panX, panY: state.panY };
      try {
        canvas.setPointerCapture(e.pointerId);
      } catch (_) {
        // 忽略指针捕获失败。
      }
      canvas.classList.add('is-dragging');
      e.preventDefault();
    });
    canvas.addEventListener('pointermove', (e) => {
      if (!drag || e.pointerId !== drag.id) return;
      state.panX = drag.panX + (e.clientX - drag.x);
      state.panY = drag.panY + (e.clientY - drag.y);
      requestRender();
    });
    const endDrag = (e) => {
      if (!drag) return;
      if (e && e.pointerId !== undefined && e.pointerId !== drag.id) return;
      drag = null;
      canvas.classList.remove('is-dragging');
    };
    canvas.addEventListener('pointerup', endDrag);
    canvas.addEventListener('pointercancel', endDrag);
    canvas.addEventListener('lostpointercapture', endDrag);
    canvas.addEventListener(
      'wheel',
      (e) => {
        if (!state.def) return;
        e.preventDefault();
        const unit = e.deltaMode === 1 ? 0.045 : 0.0015;
        const factor = clamp(Math.exp(-e.deltaY * unit), 0.5, 2);
        zoomAt(factor, e.clientX, e.clientY);
      },
      { passive: false }
    );
    canvas.addEventListener('dblclick', () => {
      if (state.def) fitView('all');
    });

    // 视图按钮
    const zoomCenter = (factor) => {
      const rect = canvas.getBoundingClientRect();
      zoomAt(factor, rect.left + rect.width / 2, rect.top + rect.height / 2);
    };
    dom.btnZoomIn.addEventListener('click', () => zoomCenter(1.25));
    dom.btnZoomOut.addEventListener('click', () => zoomCenter(0.8));
    dom.btnFitAll.addEventListener('click', () => fitView('all'));
    dom.btnFitFrame.addEventListener('click', () => fitView('frame'));

    // 播放控制
    dom.btnPlay.addEventListener('click', togglePlay);
    dom.btnStepBack.addEventListener('click', () => stepFrame(-1));
    dom.btnStepFwd.addEventListener('click', () => stepFrame(1));
    dom.timeline.addEventListener('input', onTimelineInput);
    dom.timeline.addEventListener('pointerdown', beginScrub);
    dom.timeline.addEventListener('change', endScrub);
    window.addEventListener('pointerup', () => {
      if (state.scrubbing) endScrub();
    });
    dom.speedSelect.addEventListener('change', () => {
      const v = parseFloat(dom.speedSelect.value);
      state.speed = Number.isFinite(v) && v > 0 ? v : 1;
      updateTimeUI();
    });
    dom.loopToggle.addEventListener('change', () => {
      state.loop = dom.loopToggle.checked;
    });
    dom.interpToggle.addEventListener('change', () => {
      state.interp = dom.interpToggle.checked;
      updateInspector();
      requestRender();
    });
    dom.subpixelToggle.addEventListener('change', () => {
      state.subpixel = dom.subpixelToggle.checked;
      updateInspector();
      requestRender();
    });
    dom.boardToggle.addEventListener('change', () => {
      state.showBoard = dom.boardToggle.checked;
      requestRender();
    });
    dom.missingToggle.addEventListener('change', () => {
      state.missingMarkers = dom.missingToggle.checked;
      requestRender();
    });

    // 轨道面板
    dom.trackList.addEventListener('click', (e) => {
      const row = e.target.closest('.track-row');
      if (!row) return;
      const idx = Number(row.dataset.index);
      if (!Number.isInteger(idx) || idx < 0) return;
      const actionBtn = e.target.closest('button[data-action]');
      if (actionBtn) {
        e.stopPropagation();
        const action = actionBtn.dataset.action;
        if (action === 'eye') {
          if (state.hidden.has(idx)) state.hidden.delete(idx);
          else state.hidden.add(idx);
        } else if (action === 'solo') {
          if (state.solo.has(idx)) state.solo.delete(idx);
          else state.solo.add(idx);
        }
        renderTrackList();
        updateInspector();
        requestRender();
        return;
      }
      selectTrack(idx);
    });
    dom.trackList.addEventListener('keydown', (e) => {
      const row = e.target.closest('.track-row');
      if (!row || e.target !== row) return;
      if (e.key === 'Enter' || e.key === ' ') {
        e.preventDefault();
        e.stopPropagation();
        selectTrack(Number(row.dataset.index));
      }
    });
    dom.trackSearch.addEventListener('input', () => {
      state.trackFilter = dom.trackSearch.value;
      renderTrackList(true);
    });
    dom.btnShowAll.addEventListener('click', () => {
      state.hidden.clear();
      state.solo.clear();
      renderTrackList();
      updateInspector();
      requestRender();
    });
    dom.btnClearSolo.addEventListener('click', () => {
      if (!state.solo.size) return;
      state.solo.clear();
      renderTrackList();
      updateInspector();
      requestRender();
    });

    // 拖放
    const isFileDrag = (e) => {
      const dt = e.dataTransfer;
      if (!dt) return false;
      const types = Array.from(dt.types || []);
      return types.includes('Files');
    };
    window.addEventListener('dragenter', (e) => {
      if (!isFileDrag(e)) return;
      e.preventDefault();
      state.dropDepth += 1;
      dom.dropGlobal.hidden = false;
    });
    window.addEventListener('dragover', (e) => {
      if (!isFileDrag(e)) return;
      e.preventDefault();
      e.dataTransfer.dropEffect = 'copy';
    });
    window.addEventListener('dragleave', (e) => {
      if (!isFileDrag(e)) return;
      state.dropDepth = Math.max(0, state.dropDepth - 1);
      if (state.dropDepth === 0) dom.dropGlobal.hidden = true;
    });
    window.addEventListener('drop', (e) => {
      if (!isFileDrag(e)) return;
      e.preventDefault();
      state.dropDepth = 0;
      dom.dropGlobal.hidden = true;
      handleFileList(e.dataTransfer.files);
    });

    // 快捷键
    window.addEventListener('keydown', (e) => {
      if (e.key === 'Escape') {
        if (state.modalOpen) {
          e.preventDefault();
          closeDiagnostics();
          return;
        }
        if (!dom.dropGlobal.hidden) {
          dom.dropGlobal.hidden = true;
          state.dropDepth = 0;
          return;
        }
        return;
      }
      if (state.modalOpen) return;
      const target = e.target;
      const tag = target && target.tagName ? target.tagName : '';
      if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || (target && target.isContentEditable)) return;
      if (e.ctrlKey || e.metaKey || e.altKey) return;
      if (e.key === ' ' || e.code === 'Space') {
        if (target && target.closest && target.closest('button')) return;
        e.preventDefault();
        togglePlay();
      } else if (e.key === 'ArrowLeft') {
        e.preventDefault();
        stepFrame(e.shiftKey ? -10 : -1);
      } else if (e.key === 'ArrowRight') {
        e.preventDefault();
        stepFrame(e.shiftKey ? 10 : 1);
      } else if (e.key === 'Home') {
        if (!state.def) return;
        e.preventDefault();
        setPlaying(false);
        state.time = 0;
        updateTimeUI();
        updateInspector();
        requestRender();
      } else if (e.key === 'End') {
        if (!state.def) return;
        e.preventDefault();
        setPlaying(false);
        state.time = state.maxT;
        updateTimeUI();
        updateInspector();
        requestRender();
      } else if (e.key === '/') {
        e.preventDefault();
        dom.librarySearch.focus();
        dom.librarySearch.select();
      } else if (e.key === 'f' || e.key === 'F') {
        fitView('frame');
      } else if (e.key === 'a' || e.key === 'A') {
        fitView('all');
      } else if (e.key === '[') {
        moveTrackSelection(-1);
      } else if (e.key === ']') {
        moveTrackSelection(1);
      }
    });
  }

  // ---------------------------------------------------------------------
  // 启动
  // ---------------------------------------------------------------------

  async function init() {
    bindEvents();
    if ('ResizeObserver' in window) {
      const ro = new ResizeObserver(() => resizeCanvas());
      ro.observe(dom.canvasWrap);
    } else {
      window.addEventListener('resize', resizeCanvas);
    }
    resizeCanvas();
    showStageEmpty(true, '正在载入图集与资源库…', '连接本地查看器服务器', true);
    try {
      const [atlasRes, libRes] = await Promise.all([fetchJSON('/api/atlas'), fetchJSON('/api/library')]);
      state.atlas = atlasRes.images && atlasRes.pages
        ? { images: atlasRes.images, pages: atlasRes.pages, stats: atlasRes.stats || {} }
        : { images: {}, pages: {}, stats: {} };
      state.library = { groups: Array.isArray(libRes.groups) ? libRes.groups : [] };
    } catch (err) {
      const msg = err && err.message ? err.message : String(err);
      showStageError('初始化失败', `${msg}。请确认 Python 查看器服务器仍在运行，然后刷新页面。`);
      dom.sourceBar.className = 'source-bar is-error';
      dom.sourceName.textContent = '无法连接服务器';
      dom.formatBadge.hidden = true;
      return;
    }
    renderLibrary();
    const initial = pickInitialFile();
    if (!initial) {
      showStageError('资源库中没有可加载的文件', '可将 .xnb / .reanim / .reanim.compiled 拖入窗口，或点击右上角“打开文件”。');
      return;
    }
    await loadPath(initial.file.path);
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', init);
  } else {
    init();
  }
})();
