/* ==========================================================================
   EarlyBird 桌面外壳 · 注入脚本
   --------------------------------------------------------------------------
   只在 WebView2 宿主里生效：第一行拿不到 chrome.webview 就直接 return，
   所以用普通浏览器打开同一份 index.html 时，页面行为与原来 100% 一致。

   做四件事：
     ① 顶栏拖动 —— 首选原生：宿主开了 IsNonClientRegionSupportEnabled，
              .topbar 标成 app-region:drag，拖动/双击最大化/右键系统菜单由系统
              原生处理（零延迟、跟手、保留 Aero Snap）；老运行时回退
              postMessage → 宿主 DragMove 的兜底链路
     ② 窗口控制按钮（最小化 / 最大化 / 关闭）注入到 .topbar__right
     ③ 窗口边缘 → 把光标换成缩放方向，并按住后把位移报给宿主
              （最大 1 屏、最小 380×460 的尺寸限制由宿主执行）
     ④ 桥：宿主 → 页面 的提示条（复用网页自己的 .toast 样式与 sprite 图标）、
            页面 → 宿主 的偏好同步（localStorage.setItem 打补丁）
   ========================================================================== */
(function () {
  'use strict';

  var bridge = window.chrome && window.chrome.webview;
  if (!bridge) return;

  /* 宿主在注入脚本最前面写入：原生非客户区支持（app-region）是否可用。
     可用 → 顶栏拖动/双击最大化/右键菜单全走系统原生路径，这里只负责
     布置拖动区与最外圈让位条；不可用 → 走 postMessage 兜底链路。 */
  var NATIVE = window.__ebNativeNC === true;

  /* documentElement 必须用时再取：本脚本在「文档创建时」执行，
     那一刻 <html> 还没建出来，顶部缓存会把 null 用一整个生命周期
     （第一版把 root 缓存在这里，boot 一半的步骤都因此悄悄失效）。 */
  function rootEl() { return document.documentElement; }

  function post(msg) { try { bridge.postMessage(msg); } catch (e) { } }

  function esc(s) {
    return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) {
      return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
    });
  }

  /* ==========================================================================
     图标：与网页自绘 sprite 同一套语言（24 视框 / 圆头圆角 / 描边 1.8）
     ========================================================================== */
  var ICONS = {
    minimize: '<path d="M5 12h14"/>',
    maximize: '<rect x="4.75" y="4.75" width="14.5" height="14.5" rx="2.7"/>',
    restore: '<rect x="8.6" y="3.7" width="11.7" height="11.7" rx="2.5"/>' +
             '<path d="M15.7 16.1v2.2a2.5 2.5 0 0 1-2.5 2.5H6.2a2.5 2.5 0 0 1-2.5-2.5v-7' +
             'a2.5 2.5 0 0 1 2.5-2.5h2.2"/>',
    close: '<path d="M6.1 6.1l11.8 11.8M17.9 6.1L6.1 17.9"/>'
  };
  function icon(name, cls) {
    return '<svg class="ic' + (cls ? ' ' + cls : '') + '" viewBox="0 0 24 24" fill="none"' +
           ' stroke="currentColor" stroke-width="1.8" stroke-linecap="round"' +
           ' stroke-linejoin="round" aria-hidden="true" focusable="false">' +
           ICONS[name] + '</svg>';
  }

  /* 拖动 / 双击时忽略这些交互元素 —— 点开关、点按钮不该变成拖窗口 */
  var INTERACTIVE = 'button,a,input,label,select,textarea,.win-ctl,.theme-switch,.switch';
  function isInteractive(t) { return !!(t && t.closest && t.closest(INTERACTIVE)); }

  /* ==========================================================================
     ① 顶栏：拖动 / 双击最大化 / 右键系统菜单
     原生支持时这里什么都不做 —— .topbar 的 app-region:drag 已把它交给系统，
     JS 再拦 pointer 事件只会和系统拖动打架。仅兜底链路需要下面这三个监听。
     ========================================================================== */
  function initTitleBar() {
    if (NATIVE) return;

    var bar = document.querySelector('.topbar');
    if (!bar) return;

    var dragTrack = null;
    function clearDragTrack() {
      if (!dragTrack) return;
      dragTrack = null;
      window.removeEventListener('pointermove', onTitleMove, true);
      window.removeEventListener('pointerup', clearDragTrack, true);
      window.removeEventListener('pointercancel', clearDragTrack, true);
      window.removeEventListener('blur', clearDragTrack);
    }
    function onTitleMove(ev) {
      if (!dragTrack) return;
      if (!(ev.buttons & 1)) { clearDragTrack(); return; }
      if (Math.abs(ev.clientX - dragTrack.x) >= 3 || Math.abs(ev.clientY - dragTrack.y) >= 3) {
        clearDragTrack();
        post({ type: 'dragStart' });
      }
    }

    bar.addEventListener('pointerdown', function (ev) {
      if (ev.button !== 0 || !ev.isPrimary) return;
      if (isInteractive(ev.target)) return;
      if (ev.target && ev.target.closest && ev.target.closest('.eb-edges')) return;
      if (ev.detail >= 2) {
        clearDragTrack();
        ev.preventDefault();
        post({ type: 'toggleMaximize' });
        return;
      }
      dragTrack = { x: ev.clientX, y: ev.clientY };
      window.addEventListener('pointermove', onTitleMove, true);
      window.addEventListener('pointerup', clearDragTrack, true);
      window.addEventListener('pointercancel', clearDragTrack, true);
      window.addEventListener('blur', clearDragTrack);
    }, true);

    bar.addEventListener('contextmenu', function (ev) {
      if (isInteractive(ev.target)) return;
      ev.preventDefault();
      post({ type: 'systemMenu', x: ev.screenX, y: ev.screenY });
    }, true);
  }

  var winCtlEl = null, edgeWrap = null, rsShield = null;
  var resizing = false, pending = null, rafId = 0, isMax = false;

  function applyMaxState(maximized) {
    isMax = !!maximized;
    if (winCtlEl) {
      if (isMax) winCtlEl.setAttribute('data-win-max', '1');
      else winCtlEl.removeAttribute('data-win-max');
    }
    if (edgeWrap) edgeWrap.hidden = isMax;
  }

  /* ==========================================================================
     ② 窗口控制按钮
     ========================================================================== */
  function initWindowControls() {
    var right = document.querySelector('.topbar__right');
    if (!right || right.querySelector('.win-ctl')) return;

    var box = document.createElement('div');
    box.className = 'win-ctl';
    box.setAttribute('role', 'group');
    box.setAttribute('aria-label', '窗口控制');
    box.innerHTML =
      '<button class="win-ctl__btn" type="button" data-act="minimize"' +
      ' title="最小化" aria-label="最小化">' + icon('minimize') + '</button>' +
      '<button class="win-ctl__btn" type="button" data-act="toggleMaximize"' +
      ' title="最大化 / 还原" aria-label="最大化或还原">' +
      icon('maximize', 'win-ctl__ico--max') +
      icon('restore', 'win-ctl__ico--restore') + '</button>' +
      '<button class="win-ctl__btn win-ctl__btn--close" type="button" data-act="close"' +
      ' title="关闭" aria-label="关闭">' + icon('close') + '</button>';

    var closePressed = false;
    function resetClose() { closePressed = false; }
    function onWinPointerUp(ev) {
      if (!closePressed) return;
      /* 捕获阶段只在指针落点已离开关闭按钮时才提前复位，避免先于按钮 pointerup 把 closePressed 清空 */
      var onClose = ev && ev.target && ev.target.closest ? ev.target.closest('[data-act="close"]') : null;
      if (!onClose) closePressed = false;
    }

    box.addEventListener('pointerdown', function (ev) {
      if (ev.button !== 0 || !ev.isPrimary) return;
      var btn = ev.target && ev.target.closest ? ev.target.closest('[data-act]') : null;
      if (!btn) return;
      var act = btn.getAttribute('data-act');
      ev.stopPropagation();
      if (act === 'minimize' || act === 'toggleMaximize') {
        closePressed = false;
        ev.preventDefault();
        post({ type: 'window', action: act });
      } else if (act === 'close') {
        closePressed = true;
      }
    });

    box.addEventListener('pointerup', function (ev) {
      if (!closePressed || ev.button !== 0 || !ev.isPrimary) return;
      closePressed = false;
      var btn = ev.target && ev.target.closest ? ev.target.closest('[data-act="close"]') : null;
      if (!btn) return;
      ev.preventDefault();
      ev.stopPropagation();
      post({ type: 'window', action: 'close' });
    });

    box.addEventListener('click', function (ev) {
      if (ev.detail !== 0) { ev.stopPropagation(); return; } /* 鼠标已由 pointerdown/pointerup 处理，仅保留键盘触发 */
      var btn = ev.target && ev.target.closest ? ev.target.closest('[data-act]') : null;
      if (!btn) return;
      ev.stopPropagation();
      post({ type: 'window', action: btn.getAttribute('data-act') });
    });

    window.addEventListener('pointerup', onWinPointerUp, true);
    window.addEventListener('pointercancel', resetClose, true);
    window.addEventListener('blur', resetClose);

    winCtlEl = box;
    right.appendChild(box);
    applyMaxState(isMax);
  }

  /* ==========================================================================
     ③ 窗口边缘缩放（轻量 8 边条，仅拖拽中挂载临时监听，零全局样式重算）
     ========================================================================== */
  function flush() {
    rafId = 0;
    if (!pending) return;
    post({ type: 'resizeMove', x: pending.x, y: pending.y });
    pending = null;
  }

  function onDragMove(ev) {
    if (!resizing) return;
    if (!(ev.buttons & 1)) { endResize(); return; }
    pending = { x: ev.screenX, y: ev.screenY };
    if (!rafId) rafId = requestAnimationFrame(flush);
  }

  function onDragUp() {
    if (resizing) endResize();
  }

  function endResize() {
    if (rsShield) rsShield.removeAttribute('data-rs');
    if (!resizing) return;
    resizing = false;
    pending = null;
    if (rafId) { cancelAnimationFrame(rafId); rafId = 0; }
    window.removeEventListener('mousemove', onDragMove, true);
    window.removeEventListener('mouseup', onDragUp, true);
    window.removeEventListener('blur', endResize);
    post({ type: 'resizeEnd' });
  }

  function initResize() {
    if (!document.body || edgeWrap) return;
    edgeWrap = document.createElement('div');
    edgeWrap.className = 'eb-edges';
    edgeWrap.setAttribute('aria-hidden', 'true');
    edgeWrap.hidden = isMax;
    edgeWrap.innerHTML = ['n', 's', 'w', 'e', 'nw', 'ne', 'sw', 'se'].map(function (edge) {
      return '<div class="eb-edge eb-edge--' + edge + '" data-edge="' + edge + '"></div>';
    }).join('');

    rsShield = document.createElement('div');
    rsShield.className = 'eb-rs-shield';
    rsShield.setAttribute('aria-hidden', 'true');

    edgeWrap.addEventListener('mousedown', function (ev) {
      if (ev.button !== 0 || isMax) return;
      var target = ev.target && ev.target.closest ? ev.target.closest('[data-edge]') : null;
      if (!target) return;
      var edge = target.getAttribute('data-edge');
      if (!edge) return;
      resizing = true;
      rsShield.setAttribute('data-rs', edge);
      window.addEventListener('mousemove', onDragMove, true);
      window.addEventListener('mouseup', onDragUp, true);
      window.addEventListener('blur', endResize);
      post({ type: 'resizeStart', edge: edge, x: ev.screenX, y: ev.screenY });
      ev.preventDefault();
      ev.stopPropagation();
    });

    document.body.appendChild(edgeWrap);
    document.body.appendChild(rsShield);
  }

  /* ==========================================================================
     ④ 桥
     ========================================================================== */

  /* 宿主 → 页面：在右上角弹一条与网页原生提示条同款的信息（同位置、同配色、
     同 3.5s 停留、同底部进度条）—— 复用网页自己的 CSS 与 sprite，不另造一套。 */
  function toast(kind, text) {
    var wrap = document.getElementById('toastWrap');
    if (!wrap) return;
    kind = kind || 'info';
    var name = kind === 'early' ? 'sunrise' : kind === 'normal' ? 'check'
             : kind === 'late' ? 'alert' : 'info';
    var el = document.createElement('div');
    el.className = 'toast toast--' + kind;
    el.innerHTML =
      '<span class="toast__ico"><svg class="ic" style="--ic:16px" viewBox="0 0 24 24"' +
      ' aria-hidden="true" focusable="false"><use href="#i-' + name + '"/></svg></span>' +
      '<span class="toast__msg">' + esc(text) + '</span>' +
      '<i class="toast__bar" aria-hidden="true"></i>';
    wrap.appendChild(el);
    while (wrap.children.length > 4) wrap.removeChild(wrap.firstChild);
    setTimeout(function () { if (el.parentNode) el.parentNode.removeChild(el); }, 3900);
  }

  /* 页面 → 宿主：偏好同步。
     网页把整库 JSON 写进 localStorage，外壳需要读到 settings.autoStart
     才能真正落地「开机自启」（网页自己无权写注册表，原先只存了偏好）。 */
  function initStorageBridge() {
    try {
      var native = localStorage.setItem;
      if (!native || native.__earlybird) return;
      var patched = function (k, v) {
        native.call(localStorage, k, v);
        var keyStr = String(k), payload = String(v);
        if (keyStr === 'morning-checkin:v1') {
          try {
            var obj = JSON.parse(payload);
            if (obj && obj.settings && typeof obj.settings === 'object') {
              payload = JSON.stringify({
                settings: {
                  autoStart: obj.settings.autoStart,
                  exportDir: obj.settings.exportDir
                }
              });
            }
          } catch (e) { }
        }
        post({ type: 'storage', key: keyStr, value: payload });
      };
      patched.__earlybird = true;
      /* defineProperty 而不是直接赋值：原生 setItem 是不可枚举的，
         直接赋值会让 Object.keys(localStorage) 多出一个 "setItem" */
      Object.defineProperty(localStorage, 'setItem', {
        value: patched, writable: true, configurable: true, enumerable: false
      });
    } catch (e) { }
  }

  function report() {
    var root = rootEl();
    post({
      type: 'ready',
      dpr: window.devicePixelRatio || 1,
      theme: (root && root.getAttribute('data-theme')) || 'light'
    });
  }

  /* 主题变化时同步给宿主（宿主要用它调窗口圆角边框的颜色） */
  function watchTheme() {
    var root = rootEl();
    if (!root) return;
    try {
      new MutationObserver(function () {
        var r = rootEl();
        post({ type: 'theme', theme: (r && r.getAttribute('data-theme')) || 'light' });
      }).observe(root, { attributes: true, attributeFilter: ['data-theme'] });
    } catch (e) { }
  }

  bridge.addEventListener('message', function (ev) {
    var m = ev && ev.data;
    if (!m || typeof m !== 'object') return;
    switch (m.type) {
      case 'winstate':
        applyMaxState(!!m.maximized);
        break;
      case 'toast':
        toast(m.kind, m.text);
        break;
      case 'pickDirResult':
        /* 设置页「导出文件夹」：宿主弹完系统对话框把结果带回，页面在 __ebOnPickDir 里落盘偏好 */
        if (typeof window.__ebOnPickDir === 'function') window.__ebOnPickDir(m.path);
        break;
    }
  });

  /* 原生非客户区开启时布置两样东西：
     ① html[data-eb-nc] 属性 —— 激活 inject.css 里的 app-region 规则（顶栏 → 标题栏）
     ② 三条 8px 让位条 —— 把窗口最外一圈从「标题栏」改回「客户区」，
        否则顶栏高度内的边缘会被标题栏吃掉，n/w/e 三个方向的缩放带失效 */
  function initNativeChrome() {
    if (!NATIVE) return;
    var root = rootEl();
    if (!root || !document.body) return;
    root.setAttribute('data-eb-nc', '');
    ['eb-ncstrip--t', 'eb-ncstrip--l', 'eb-ncstrip--r'].forEach(function (cls) {
      var d = document.createElement('div');
      d.className = 'eb-ncstrip ' + cls;
      d.setAttribute('aria-hidden', 'true');
      document.body.appendChild(d);
    });
  }

  /* ==========================================================================
     启动
     每一步独立兜底：任何一步抛错只损失那一个功能，不再拖垮后面的步骤
     （旧写法是顺序直调，watchTheme 在 report 之前炸掉会把 dpr/主题回报一起带走）。
     ========================================================================== */
  function boot() {
    var root = rootEl();
    isMax = !!(root && root.hasAttribute('data-win-max'));
    [initNativeChrome, initTitleBar, initWindowControls,
     initResize, initStorageBridge, watchTheme, report].forEach(function (fn) {
      try { fn(); } catch (e) { console.error('[EarlyBird shell]', fn.name, e); }
    });
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', boot, { once: true });
  } else {
    boot();
  }
})();
