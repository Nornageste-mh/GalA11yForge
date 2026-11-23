namespace GalA11yForge.Generators.Templates;

/// <summary>
/// TyranoScript 的单一 JS 注入补丁（ES5，旧 Chromium / NW.js 兼容）。
///
/// <para>
/// 这个模板是 6 件生成物里唯一有运行逻辑的一件：隐藏 aria-live 公告层、
/// MutationObserver 监听 <c>#root_layer_system</c> 的消息/名字/选项、
/// backlog 热键兜底、以及不含台词的 <c>[A11ySpeech]</c> 日志。
/// </para>
///
/// <para>
/// 硬性边界：不读游戏剧本、不写台词正文（config.textLog=true 时才写原文）、
/// 不抢推进键/方向键，只注册 Ctrl+Alt 组合键。许可证 MIT，见 NOTICE-A11Y.txt。
/// </para>
/// </summary>
internal static class TyranoScriptTemplate
{
    public const string PluginName = "GalA11y_Tyrano";

    public const string Text = """
/**
 * GalA11y_Tyrano.js
 *
 * GalA11y Forge 生成的 TyranoScript 无障碍注入补丁（单文件 IIFE，ES5 兼容）。
 *
 * 能力：
 *   - 隐藏公告层 #gala11y-live（aria-live=polite）/ #gala11y-assert（assertive）；
 *   - MutationObserver 监听 #root_layer_system，按消息块 160ms 防抖后整句朗读；
 *   - 名字框 .chara_name_area、选项 div.glink_button 变化时用 assertive 公告；
 *   - backlog 兜底热键 Ctrl+Alt+R：重读 .backlog_text 最近一行；
 *   - 默认只写不含台词的 gala11y-speech.log；config.textLog=true 才写原文。
 *
 * 许可证：MIT（见 NOTICE-A11Y.txt）。不随包分发 TyranoScript 引擎本体，
 * 也未复制任何第三方插件代码；只使用公开 DOM 结构 + 标准 aria-live。
 *
 * 已知限制：未在真实 TyranoScript 游戏、NW.js 与 NVDA/NVDA 上真机验证；
 * Tyrano 换主题/魔改 DOM 后锚点可能失效；图片与画面内文字不会被朗读。
 */
(function () {
  'use strict';

  var PLUGIN_NAME = 'GalA11y_Tyrano';
  var DEFAULT_CONFIG = {
    lang: 'zh-CN',
    dedupeMs: 500,
    debounceMs: 160,
    textLog: false,
    announceName: true,
    announceChoices: true,
    announceBacklog: true
  };

  var config = {};
  var liveEl = null;
  var assertEl = null;
  var logEl = null;
  var observer = null;
  var attachedSystem = null;
  var messageTimer = null;
  var choiceTimer = null;
  var nameTimer = null;
  var lastAnnounceText = '';
  var lastAnnounceAt = 0;
  var lastChoiceText = '';
  var seq = 0;
  var unicodeReadable = null;
  var attachTimer = null;
  var watchdogTimer = null;

  function warn(err) {
    try {
      if (window.console && window.console.warn) {
        window.console.warn('[GalA11y_Tyrano] ' + (err && err.message ? err.message : err));
      }
    } catch (ignored) {
      // 诊断输出失败不能影响游戏。
    }
  }

  function safe(fn) {
    try {
      fn();
    } catch (err) {
      warn(err);
    }
  }

  function extendConfig() {
    config = config || {};
    var overrides = window.GalA11yTyranoConfig;
    var key;
    for (key in DEFAULT_CONFIG) {
      if (Object.prototype.hasOwnProperty.call(DEFAULT_CONFIG, key)) {
        config[key] = DEFAULT_CONFIG[key];
      }
    }
    if (overrides && typeof overrides === 'object') {
      for (key in overrides) {
        if (Object.prototype.hasOwnProperty.call(overrides, key)) {
          config[key] = overrides[key];
        }
      }
    }
  }

  function ensureDocumentLang() {
    try {
      if (document.documentElement && config.lang) {
        document.documentElement.lang = String(config.lang);
      }
    } catch (err) {
      warn(err);
    }
  }

  function makeLayer(id, live) {
    var el = document.getElementById(id);
    if (el) {
      return el;
    }
    el = document.createElement('div');
    el.id = id;
    el.setAttribute('aria-live', live);
    el.setAttribute('aria-atomic', 'true');
    el.className = 'gala11y-sr-only';
    el.style.position = 'absolute';
    el.style.width = '1px';
    el.style.height = '1px';
    el.style.margin = '-1px';
    el.style.padding = '0';
    el.style.overflow = 'hidden';
    el.style.clip = 'rect(0 0 0 0)';
    el.style.whiteSpace = 'nowrap';
    el.style.border = '0';
    el.textContent = '';
    var parent = document.body || document.documentElement;
    if (parent) {
      parent.appendChild(el);
    }
    return el;
  }

  function ensureLayers() {
    liveEl = makeLayer('gala11y-live', 'polite');
    assertEl = makeLayer('gala11y-assert', 'assertive');
    logEl = makeLayer('gala11y-log', 'off');
    if (logEl) {
      logEl.setAttribute('aria-hidden', 'true');
    }
  }

  function trimText(value) {
    return String(value || '').replace(/^\s+|\s+$/g, '');
  }

  function cleanText(raw) {
    if (!raw) {
      return '';
    }
    var text = String(raw);
    text = text.replace(/\[[^\]]*\]/g, ' ');
    text = text.replace(/<[^>]*>/g, ' ');
    text = text.replace(/&nbsp;/g, ' ');
    text = text.replace(/&amp;/g, '&');
    text = text.replace(/&lt;/g, '<');
    text = text.replace(/&gt;/g, '>');
    text = text.replace(/\s+/g, ' ');
    return trimText(text);
  }

  function hasReadableText(text) {
    if (!text) {
      return false;
    }
    try {
      if (!unicodeReadable) {
        unicodeReadable = new RegExp('[\\p{L}\\p{N}]', 'u');
      }
      return unicodeReadable.test(text);
    } catch (err) {
      // 旧 Chromium 不支持 Unicode 属性类时退回“有非空白字符”。
      return /[^\s]/.test(text);
    }
  }

  function fnv1aHex(text) {
    var hash = 0x811c9dc5;
    var i;
    for (i = 0; i < text.length; i += 1) {
      hash ^= text.charCodeAt(i);
      hash = (hash + ((hash << 1) + (hash << 4) + (hash << 7) + (hash << 8) + (hash << 24))) >>> 0;
    }
    var hex = hash.toString(16);
    while (hex.length < 8) {
      hex = '0' + hex;
    }
    return hex.slice(-8);
  }

  function dirnameOf(filePath) {
    var value = String(filePath || '');
    var index = Math.max(value.lastIndexOf('/'), value.lastIndexOf('\\'));
    return index > 0 ? value.slice(0, index) : '';
  }

  function resolveGameRoot() {
    var root = '';
    try {
      if (typeof nw !== 'undefined' && nw && nw.App && nw.App.startPath) {
        root = String(nw.App.startPath);
      }
    } catch (err) {
      warn(err);
    }
    try {
      if (!root && typeof process !== 'undefined' && process.mainModule && process.mainModule.filename) {
        root = dirnameOf(process.mainModule.filename);
      }
    } catch (err2) {
      warn(err2);
    }
    try {
      if (!root && typeof process !== 'undefined' && process.cwd) {
        root = String(process.cwd());
      }
    } catch (err3) {
      warn(err3);
    }
    return root;
  }

  function appendToFile(fileName, line) {
    try {
      if (typeof require !== 'function') {
        return;
      }
      var fs = require('fs');
      var path = require('path');
      var root = resolveGameRoot();
      if (!root) {
        return;
      }
      fs.appendFileSync(path.join(root, fileName), line + '\n');
    } catch (err) {
      warn(err);
    }
  }

  function logSpeech(text) {
    seq += 1;
    var line = '[A11ySpeech] t=' + Date.now()
      + ' len=' + text.length
      + ' hash=' + fnv1aHex(text)
      + ' seq=' + seq;
    if (logEl) {
      logEl.textContent = line;
    }
    appendToFile('gala11y-speech.log', line);
    if (config.textLog) {
      appendToFile('gala11y-speech.text.log', '[A11ySpeechText] t=' + Date.now() + ' ' + text);
    }
  }

  function announce(rawText, assertive) {
    var text = cleanText(rawText);
    if (!text || !hasReadableText(text)) {
      return;
    }
    var now = Date.now();
    if (text === lastAnnounceText && (now - lastAnnounceAt) < config.dedupeMs) {
      return;
    }
    lastAnnounceText = text;
    lastAnnounceAt = now;
    logSpeech(text);

    var el = assertive ? assertEl : liveEl;
    if (!el) {
      return;
    }
    try {
      el.setAttribute('aria-live', assertive ? 'assertive' : 'polite');
      el.textContent = '';
      window.setTimeout(function () {
        try {
          el.textContent = text;
        } catch (err) {
          warn(err);
        }
      }, 10);
    } catch (err2) {
      warn(err2);
    }
  }

  function queryText(root, selector) {
    if (!root || !root.querySelectorAll) {
      return [];
    }
    var nodes = root.querySelectorAll(selector);
    var result = [];
    var i;
    for (i = 0; i < nodes.length; i += 1) {
      var text = cleanText(nodes[i].textContent);
      if (text) {
        result.push(text);
      }
    }
    return result;
  }

  function collectMessageText() {
    var system = document.getElementById('root_layer_system');
    if (!system) {
      return '';
    }
    var blocks = queryText(system, '.message_inner p');
    if (!blocks.length) {
      blocks = queryText(system, 'p');
    }
    if (!blocks.length) {
      var spans = queryText(system, 'span.current_span');
      if (spans.length) {
        blocks.push(spans[spans.length - 1]);
      }
    }
    if (!blocks.length) {
      blocks = queryText(system, '.message_inner');
    }
    return trimText(blocks.join(' '));
  }

  function scheduleMessage() {
    if (messageTimer) {
      window.clearTimeout(messageTimer);
    }
    messageTimer = window.setTimeout(function () {
      messageTimer = null;
      safe(function () {
        var text = collectMessageText();
        if (text) {
          announce(text, false);
        }
      });
    }, config.debounceMs);
  }

  function collectChoicesText() {
    var labels = queryText(document, 'div.glink_button');
    if (!labels.length) {
      return '';
    }
    if (labels.length === 1) {
      return '选项：' + labels[0];
    }
    var joined = '';
    var i;
    for (i = 0; i < labels.length; i += 1) {
      joined += (i === 0 ? '' : '；') + labels[i];
    }
    return '共 ' + labels.length + ' 个选项：' + joined;
  }

  function scheduleChoices() {
    if (!config.announceChoices) {
      return;
    }
    if (choiceTimer) {
      window.clearTimeout(choiceTimer);
    }
    choiceTimer = window.setTimeout(function () {
      choiceTimer = null;
      safe(function () {
        var text = collectChoicesText();
        if (text && text !== lastChoiceText) {
          lastChoiceText = text;
          announce(text, true);
        }
      });
    }, 120);
  }

  function scheduleName() {
    if (!config.announceName) {
      return;
    }
    if (nameTimer) {
      window.clearTimeout(nameTimer);
    }
    nameTimer = window.setTimeout(function () {
      nameTimer = null;
      safe(function () {
        var labels = queryText(document, '.chara_name_area');
        var text = labels.length ? labels[labels.length - 1] : '';
        if (text) {
          announce('名字：' + text, true);
        }
      });
    }, 80);
  }

  function speakBacklog() {
    if (!config.announceBacklog) {
      return;
    }
    safe(function () {
      var texts = queryText(document, '.backlog_text');
      if (!texts.length) {
        announce('没有可重读的文本。', true);
        return;
      }
      var names = queryText(document, '.backlog_chara_name');
      var name = names.length ? names[names.length - 1] : '';
      var text = texts[texts.length - 1];
      announce(name ? name + '：' + text : text, true);
    });
  }

  function matchesSelector(el, selector) {
    if (!el || el.nodeType !== 1) {
      return false;
    }
    try {
      var matcher = el.matches || el.webkitMatchesSelector || el.msMatchesSelector;
      return matcher ? matcher.call(el, selector) : false;
    } catch (err) {
      warn(err);
      return false;
    }
  }

  function closestMatch(el, selector) {
    var node = el;
    while (node && node.nodeType === 1) {
      if (matchesSelector(node, selector)) {
        return node;
      }
      node = node.parentNode;
    }
    return null;
  }

  function isInsideMessageArea(el) {
    var system = attachedSystem || document.getElementById('root_layer_system');
    if (!system) {
      return false;
    }
    var node = el;
    while (node && node.nodeType === 1) {
      if (node === system) {
        return true;
      }
      node = node.parentNode;
    }
    return false;
  }

  function nodeContainsSelector(node, selector) {
    if (!node || node.nodeType !== 1) {
      return false;
    }
    if (matchesSelector(node, selector)) {
      return true;
    }
    try {
      return !!node.querySelector(selector);
    } catch (err) {
      warn(err);
      return false;
    }
  }

  function onMutations(mutations) {
    var i;
    for (i = 0; i < mutations.length; i += 1) {
      var mutation = mutations[i];
      var target = mutation.target;
      var el = target && target.nodeType === 1 ? target : (target ? target.parentNode : null);
      if (!el) {
        continue;
      }
      var addedNodes = mutation.addedNodes || [];
      var hasChoice = nodeContainsSelector(el, 'div.glink_button');
      var j;
      for (j = 0; j < addedNodes.length; j += 1) {
        if (nodeContainsSelector(addedNodes[j], 'div.glink_button')) {
          hasChoice = true;
        }
      }
      if (hasChoice) {
        scheduleChoices();
      }
      if (closestMatch(el, '.chara_name_area')) {
        scheduleName();
      } else if (isInsideMessageArea(el)) {
        scheduleMessage();
      }
    }
  }

  function attachObserver() {
    var system = document.getElementById('root_layer_system');
    if (!system) {
      return false;
    }
    if (!observer) {
      if (typeof MutationObserver !== 'undefined') {
        observer = new MutationObserver(function (mutations) {
          safe(function () {
            onMutations(mutations);
          });
        });
      } else if (typeof WebKitMutationObserver !== 'undefined') {
        observer = new WebKitMutationObserver(function (mutations) {
          safe(function () {
            onMutations(mutations);
          });
        });
      }
    }
    if (!observer) {
      return false;
    }
    try {
      observer.disconnect();
    } catch (ignored) {
      // 忽略。
    }
    try {
      observer.observe(system, { childList: true, subtree: true, characterData: true });
    } catch (err) {
      try {
        observer.observe(system, { childList: true, subtree: true });
      } catch (err2) {
        warn(err2);
        return false;
      }
    }
    attachedSystem = system;
    return true;
  }

  function onKeyDown(event) {
    if (!event || !event.ctrlKey || !event.altKey) {
      return;
    }
    var key = event.key ? String(event.key).toLowerCase() : '';
    if (key === 'r' || event.keyCode === 82) {
      try {
        event.preventDefault();
      } catch (ignored) {
        // 忽略。
      }
      speakBacklog();
    }
  }

  function boot() {
    safe(function () {
      extendConfig();
      ensureLayers();
      ensureDocumentLang();
      if (attachObserver()) {
        safe(scheduleMessage);
      } else {
        var tries = 0;
        attachTimer = window.setInterval(function () {
          tries += 1;
          if (attachObserver() || tries >= 120) {
            window.clearInterval(attachTimer);
            attachTimer = null;
          }
        }, 250);
      }
      if (watchdogTimer) {
        window.clearInterval(watchdogTimer);
      }
      watchdogTimer = window.setInterval(function () {
        safe(function () {
          if (!document.getElementById('root_layer_system')) {
            attachedSystem = null;
            return;
          }
          if (!attachedSystem || !document.documentElement.contains(attachedSystem)) {
            attachObserver();
          }
        });
      }, 2000);
    });
  }

  window.GalA11y = {
    pluginName: PLUGIN_NAME,
    config: config,
    announce: function (text) {
      announce(text, false);
    },
    announceAssertive: function (text) {
      announce(text, true);
    },
    speakBacklog: speakBacklog
  };

  try {
    document.addEventListener('keydown', onKeyDown, true);
  } catch (err) {
    warn(err);
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', boot, false);
  } else {
    boot();
  }
}());
""";
}
