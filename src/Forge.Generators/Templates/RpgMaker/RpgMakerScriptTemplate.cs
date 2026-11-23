namespace GalA11yForge.Generators.Templates;

/// <summary>
/// RPG Maker MV/MZ 的单一 JS 插件（ES5，不依赖 BepInEx / Node 之外没有强制依赖）。
///
/// <para>
/// 这个模板是 6 件生成物里唯一有运行逻辑的一件：公告层、窗口钩子、日志。
/// 不复制 F&amp;H 的游戏专用逻辑，只保留 aria-live 公告、窗口/对话/选项/战斗 hook、
/// namebox 与日志这几类通用能力。
/// </para>
///
/// <para>
/// 上游（MIT）：aefren/fear-and-hunger-accessibility、craigbrett17/rpgmaker-mv-access；
/// 完整版权与许可全文见 NOTICE-A11Y.txt，生成时一并写出。
/// </para>
/// </summary>
internal static class RpgMakerScriptTemplate
{
    public const string PluginName = "GalA11y_RPGMaker";

    public const string Text = """
/**
 * GalA11y_RPGMaker.js
 *
 * GalA11y Forge 生成的 RPG Maker MV/MZ 无障碍插件（单一文件，ES5 兼容）。
 *
 * 能力：
 *   - 隐藏公告层 #gala11y-announce / #gala11y-assert / #gala11y-log（aria-live）；
 *   - 朗读对话、选项、菜单/列表、名字框、地图名、存档列表、战斗文字、滚动文本；
 *   - 默认只走 aria-live（不双读）；把 config.useSpeechSynthesis 打开可改用 speechSynthesis；
 *   - 默认只写不含台词的 GalA11ySpeech.log；config.textLog=true 才写 GalA11ySpeech.text.log。
 *
 * 许可证：MIT。本文件参考并改编自以下 MIT 上游项目（完整许可见 NOTICE-A11Y.txt）：
 *   - aefren/fear-and-hunger-accessibility
 *     Copyright (c) 2026 aefren (Fear & Hunger Accessibility Mod)
 *   - craigbrett17/rpgmaker-mv-access
 *     Copyright (c) Craig Brett
 *
 * 已知限制：未在真实 MV/MZ 游戏上真机验证；插件冲突（Yanfly/VisuStella 等）可能覆盖
 * 本插件的 wrapper；图片/画面内文字不会被朗读。详见 README-A11Y.txt。
 */
/* global window, document, console, require, process */
(function () {
    'use strict';

    var PLUGIN_NAME = 'GalA11y_RPGMaker';
    var LOG_FILE = 'GalA11ySpeech.log';
    var TEXT_LOG_FILE = 'GalA11ySpeech.text.log';
    var LIVE_ID = 'gala11y-announce';
    var ASSERT_ID = 'gala11y-assert';
    var LOG_ID = 'gala11y-log';

    var defaults = {
        lang: 'zh-CN',
        ariaLive: true,
        useSpeechSynthesis: false,
        announceChoices: true,
        announceBattle: true,
        announceMapName: true,
        announceSaveFiles: true,
        typewriterFallback: false,
        textLog: false,
        dedupeMs: 500
    };

    var warned = {};

    function warn(message, error) {
        try {
            if (error) {
                console.warn('[GalA11y] ' + message, error);
            } else {
                console.warn('[GalA11y] ' + message);
            }
        } catch (ignored) {
            // console 不可用时保持静默：绝不能因为朗读辅助崩掉游戏。
        }
    }

    function onceWarn(key, message) {
        if (warned[key]) {
            return;
        }
        warned[key] = true;
        warn(message);
    }

    function boolValue(value, fallback) {
        if (value === undefined || value === null || value === '') {
            return fallback;
        }
        if (typeof value === 'boolean') {
            return value;
        }
        var text = String(value).toLowerCase();
        if (text === 'true' || text === '1') {
            return true;
        }
        if (text === 'false' || text === '0') {
            return false;
        }
        return fallback;
    }

    function intValue(value, fallback) {
        if (value === undefined || value === null || value === '') {
            return fallback;
        }
        var number = parseInt(String(value), 10);
        if (isNaN(number) || number <= 0) {
            return fallback;
        }
        return number;
    }

    function readPluginParameters() {
        try {
            if (window.PluginManager && typeof window.PluginManager.parameters === 'function') {
                return window.PluginManager.parameters(PLUGIN_NAME) || {};
            }
        } catch (error) {
            warn('读取插件参数失败，使用默认配置', error);
        }
        return {};
    }

    function mergeConfig(base, overlay) {
        var result = {};
        var key;
        for (key in base) {
            if (Object.prototype.hasOwnProperty.call(base, key)) {
                result[key] = base[key];
            }
        }
        if (overlay) {
            for (key in overlay) {
                if (Object.prototype.hasOwnProperty.call(overlay, key) && overlay[key] !== undefined && overlay[key] !== null) {
                    result[key] = overlay[key];
                }
            }
        }
        return result;
    }

    var parameters = readPluginParameters();
    var config = mergeConfig(defaults, {
        lang: parameters.lang,
        ariaLive: boolValue(parameters.ariaLive, defaults.ariaLive),
        useSpeechSynthesis: boolValue(parameters.useSpeechSynthesis, defaults.useSpeechSynthesis),
        announceChoices: boolValue(parameters.announceChoices, defaults.announceChoices),
        announceBattle: boolValue(parameters.announceBattle, defaults.announceBattle),
        announceMapName: boolValue(parameters.announceMapName, defaults.announceMapName),
        announceSaveFiles: boolValue(parameters.announceSaveFiles, defaults.announceSaveFiles),
        typewriterFallback: boolValue(parameters.typewriterFallback, defaults.typewriterFallback),
        textLog: boolValue(parameters.textLog, defaults.textLog),
        dedupeMs: intValue(parameters.dedupeMs, defaults.dedupeMs)
    });
    config = mergeConfig(config, window.GalA11yConfig || {});

    try {
        document.documentElement.lang = config.lang || 'zh-CN';
    } catch (ignored) {
        // document 未就绪时忽略，DOMContentLoaded 之后不再依赖它。
    }

    // ---------------------------------------------------------------- CJK 清洗

    var unicodePropertySupport = (function () {
        try {
            // ES2018+ 支持 Unicode 属性类；新内核走属性类，老内核退回控制字符表。
            return new RegExp('\\p{L}', 'u') !== null;
        } catch (ignored) {
            return false;
        }
    })();

    var controlPattern = unicodePropertySupport
        ? new RegExp('[\\p{Cc}\\p{Cf}]', 'gu')
        : new RegExp('[\\u0000-\\u001F\\u007F-\\u009F]', 'g');

    var readablePattern = unicodePropertySupport
        ? new RegExp('[\\p{L}\\p{N}]', 'u')
        : new RegExp('[0-9A-Za-z\\u00C0-\\uFFFF]');

    var rpgEscapePattern = /\\(?:[A-Za-z]+(?:\[[0-9]+\])?|[{}$.|!^\\<>])/g;
    var tagPattern = /<(?:WordWrap|SIMPLE|CENTER|BR|br)>/g;

    function sanitize(text) {
        if (text === undefined || text === null) {
            return '';
        }
        var value = String(text);
        value = value.replace(/\r\n/g, '\n').replace(/\r/g, '\n');
        value = value.replace(rpgEscapePattern, ' ');
        value = value.replace(tagPattern, ' ');
        value = value.replace(controlPattern, ' ');
        value = value.replace(/\s+/g, ' ');
        return value.replace(/^\s+|\s+$/g, '');
    }

    function isMeaningful(text) {
        if (!text) {
            return false;
        }
        return readablePattern.test(text);
    }

    // ---------------------------------------------------------------- SHA-1（日志 hash 用，纯 ES5 实现）

    function utf8Bytes(text) {
        var bytes = [];
        var i;
        try {
            var encoded = encodeURIComponent(text);
            for (i = 0; i < encoded.length; i++) {
                if (encoded.charAt(i) === '%') {
                    bytes.push(parseInt(encoded.substr(i + 1, 2), 16));
                    i += 2;
                } else {
                    bytes.push(encoded.charCodeAt(i));
                }
            }
            return bytes;
        } catch (error) {
            for (i = 0; i < text.length; i++) {
                bytes.push(text.charCodeAt(i) & 0xff);
            }
            return bytes;
        }
    }

    function rotateLeft(value, shift) {
        return ((value << shift) | (value >>> (32 - shift))) | 0;
    }

    function wordToHex(value) {
        var hex = (value >>> 0).toString(16);
        while (hex.length < 8) {
            hex = '0' + hex;
        }
        return hex;
    }

    function sha1Hex(text) {
        var bytes = utf8Bytes(text);
        var bitLength = bytes.length * 8;
        var lengthHigh = Math.floor(bitLength / 0x100000000);
        var lengthLow = bitLength >>> 0;
        bytes.push(0x80);
        while (bytes.length % 64 !== 56) {
            bytes.push(0);
        }
        bytes.push((lengthHigh >>> 24) & 0xff, (lengthHigh >>> 16) & 0xff, (lengthHigh >>> 8) & 0xff, lengthHigh & 0xff);
        bytes.push((lengthLow >>> 24) & 0xff, (lengthLow >>> 16) & 0xff, (lengthLow >>> 8) & 0xff, lengthLow & 0xff);

        var h0 = 0x67452301;
        var h1 = 0xEFCDAB89;
        var h2 = 0x98BADCFE;
        var h3 = 0x10325476;
        var h4 = 0xC3D2E1F0;
        var offset;
        var index;
        var round;
        for (offset = 0; offset < bytes.length; offset += 64) {
            var words = [];
            for (index = 0; index < 16; index++) {
                words[index] = (bytes[offset + index * 4] << 24)
                    | (bytes[offset + index * 4 + 1] << 16)
                    | (bytes[offset + index * 4 + 2] << 8)
                    | bytes[offset + index * 4 + 3];
            }
            for (index = 16; index < 80; index++) {
                words[index] = rotateLeft(words[index - 3] ^ words[index - 8] ^ words[index - 14] ^ words[index - 16], 1);
            }
            var a = h0;
            var b = h1;
            var c = h2;
            var d = h3;
            var e = h4;
            for (round = 0; round < 80; round++) {
                var f;
                var k;
                if (round < 20) {
                    f = (b & c) | ((~b) & d);
                    k = 0x5A827999;
                } else if (round < 40) {
                    f = b ^ c ^ d;
                    k = 0x6ED9EBA1;
                } else if (round < 60) {
                    f = (b & c) | (b & d) | (c & d);
                    k = 0x8F1BBCDC;
                } else {
                    f = b ^ c ^ d;
                    k = 0xCA62C1D6;
                }
                var temp = (rotateLeft(a, 5) + f + e + k + words[round]) | 0;
                e = d;
                d = c;
                c = rotateLeft(b, 30);
                b = a;
                a = temp;
            }
            h0 = (h0 + a) | 0;
            h1 = (h1 + b) | 0;
            h2 = (h2 + c) | 0;
            h3 = (h3 + d) | 0;
            h4 = (h4 + e) | 0;
        }
        return wordToHex(h0) + wordToHex(h1) + wordToHex(h2) + wordToHex(h3) + wordToHex(h4);
    }

    // ---------------------------------------------------------------- 日志（默认不含台词）

    function gameRoot() {
        try {
            if (window.nw && window.nw.App && window.nw.App.startPath) {
                return window.nw.App.startPath;
            }
        } catch (ignored) {
            // 非 NW.js 环境继续尝试下一种方式。
        }
        try {
            if (typeof require === 'function' && typeof process !== 'undefined' && process.mainModule && process.mainModule.filename) {
                return require('path').dirname(process.mainModule.filename);
            }
        } catch (ignored) {
            // 忽略。
        }
        try {
            if (typeof process !== 'undefined' && typeof process.cwd === 'function') {
                return process.cwd();
            }
        } catch (ignored) {
            // 忽略。
        }
        return '';
    }

    function appendLine(fileName, line) {
        try {
            if (typeof require !== 'function') {
                return;
            }
            var root = gameRoot();
            if (!root) {
                return;
            }
            var fs = require('fs');
            fs.appendFileSync(require('path').join(root, fileName), line, 'utf8');
        } catch (error) {
            onceWarn('log:' + fileName, '写朗读日志失败（不影响朗读）：' + (error && error.message ? error.message : error));
        }
    }

    var sequence = 0;

    function writeSpeechLog(cleanText, rawText, number) {
        var stamp;
        try {
            stamp = new Date().toISOString();
        } catch (ignored) {
            stamp = '';
        }
        var hash = sha1Hex(cleanText).substr(0, 8);
        var line = '[A11ySpeech] t=' + stamp + ' len=' + cleanText.length + ' hash=' + hash + ' seq=' + number + '\r\n';
        appendLine(LOG_FILE, line);
        if (config.textLog) {
            appendLine(TEXT_LOG_FILE, '[A11ySpeechText] t=' + stamp + ' seq=' + number + ' text=' + sanitize(rawText) + '\r\n');
        }
    }

    // ---------------------------------------------------------------- 公告层

    var lastText = '';
    var lastAt = 0;

    var srOnlyStyle = 'position:absolute;width:1px;height:1px;padding:0;margin:-1px;overflow:hidden;'
        + 'clip:rect(0,0,0,0);white-space:nowrap;border:0;';

    function createLayer(id, assertive) {
        try {
            if (document.getElementById(id)) {
                return document.getElementById(id);
            }
            var element = document.createElement('div');
            element.id = id;
            if (assertive) {
                element.setAttribute('aria-live', 'assertive');
            } else if (id === LIVE_ID) {
                element.setAttribute('aria-live', 'polite');
            }
            element.setAttribute('aria-atomic', 'true');
            element.setAttribute('role', assertive ? 'alert' : 'status');
            element.setAttribute('style', srOnlyStyle);
            document.body.appendChild(element);
            return element;
        } catch (error) {
            onceWarn('layer:' + id, '创建公告层失败（朗读可能不可用）：' + (error && error.message ? error.message : error));
            return null;
        }
    }

    function ensureLayers() {
        if (!document.body) {
            return;
        }
        createLayer(LIVE_ID, false);
        createLayer(ASSERT_ID, true);
        if (!document.getElementById(LOG_ID)) {
            try {
                var log = document.createElement('div');
                log.id = LOG_ID;
                log.setAttribute('aria-hidden', 'true');
                log.setAttribute('style', srOnlyStyle);
                document.body.appendChild(log);
            } catch (error) {
                onceWarn('layer:' + LOG_ID, '创建日志层失败：' + (error && error.message ? error.message : error));
            }
        }
    }

    function raiseLive(text, assertive) {
        var element = document.getElementById(assertive ? ASSERT_ID : LIVE_ID);
        var log = document.getElementById(LOG_ID);
        if (log) {
            log.textContent = text;
        }
        if (!element) {
            onceWarn('missing-layer', '公告层不存在，朗读文本被跳过。');
            return;
        }
        // 先清空再写入，促使读屏在连续相同结构时重新播报。
        element.textContent = '';
        window.setTimeout(function () {
            try {
                element.textContent = text;
            } catch (error) {
                onceWarn('live-write', '写入公告层失败：' + (error && error.message ? error.message : error));
            }
        }, 20);
    }

    function speak(text) {
        try {
            if (!window.speechSynthesis || !window.SpeechSynthesisUtterance) {
                onceWarn('speech', '当前环境没有 speechSynthesis，退回 aria-live。');
                raiseLive(text, false);
                return;
            }
            var utterance = new window.SpeechSynthesisUtterance(text);
            utterance.lang = config.lang || 'zh-CN';
            window.speechSynthesis.cancel();
            window.speechSynthesis.speak(utterance);
        } catch (error) {
            onceWarn('speech', 'speechSynthesis 失败，退回 aria-live：' + (error && error.message ? error.message : error));
            raiseLive(text, false);
        }
    }

    function announce(text, interrupt) {
        try {
            var clean = sanitize(text);
            if (!isMeaningful(clean)) {
                return;
            }
            var now = new Date().getTime();
            if (clean === lastText && (now - lastAt) < config.dedupeMs) {
                return;
            }
            lastText = clean;
            lastAt = now;
            sequence += 1;
            if (config.useSpeechSynthesis) {
                // 双通道只开一个：开了 speechSynthesis 就不再写 aria-live，避免双读。
                speak(clean);
            } else if (config.ariaLive !== false) {
                raiseLive(clean, interrupt === true);
            }
            writeSpeechLog(clean, text, sequence);
            return clean;
        } catch (error) {
            warn('announce 失败（不影响游戏）', error);
            return '';
        }
    }

    window.GalA11y = {
        pluginName: PLUGIN_NAME,
        config: config,
        announce: function (text, interrupt) {
            return announce(text, interrupt === true);
        },
        announceAssertive: function (text) {
            return announce(text, true);
        }
    };

    // ---------------------------------------------------------------- 钩子工具

    function prototypeOf(className) {
        var constructor = window[className];
        return (constructor && constructor.prototype) ? constructor.prototype : null;
    }

    function wrap(className, methodName, factory, label) {
        try {
            var prototype = prototypeOf(className);
            if (!prototype || typeof prototype[methodName] !== 'function') {
                return false;
            }
            var original = prototype[methodName];
            prototype[methodName] = factory(original);
            return true;
        } catch (error) {
            warn((label || (className + '.' + methodName)) + ' 安装失败（不崩游戏）', error);
            return false;
        }
    }

    function wrapInherited(className, baseClassName, methodName, after) {
        try {
            var prototype = prototypeOf(className);
            var base = prototypeOf(baseClassName);
            if (!prototype || !base || typeof base[methodName] !== 'function') {
                return false;
            }
            if (Object.prototype.hasOwnProperty.call(prototype, methodName)) {
                return false;
            }
            prototype[methodName] = function () {
                var result = base[methodName].apply(this, arguments);
                try {
                    after.apply(this, arguments);
                } catch (error) {
                    warn(className + '.' + methodName + ' 播报失败（不崩游戏）', error);
                }
                return result;
            };
            return true;
        } catch (error) {
            warn(className + '.' + methodName + ' 安装失败（不崩游戏）', error);
            return false;
        }
    }

    // ---------------------------------------------------------------- 对话

    function messageText(windowObject) {
        try {
            var state = windowObject && windowObject._textState;
            if (state && typeof state.text === 'string' && state.text.length) {
                return state.text;
            }
            if (windowObject && typeof windowObject._gala11yConverted === 'string' && windowObject._gala11yConverted.length) {
                return windowObject._gala11yConverted;
            }
            if (window.$gameMessage && typeof window.$gameMessage.allText === 'function') {
                var raw = window.$gameMessage.allText();
                if (windowObject && typeof windowObject.convertEscapeCharacters === 'function') {
                    return windowObject.convertEscapeCharacters(raw);
                }
                return raw;
            }
        } catch (error) {
            onceWarn('message-text', '读取对话文本失败：' + (error && error.message ? error.message : error));
        }
        return '';
    }

    function announceMessage(windowObject) {
        var text = messageText(windowObject);
        if (text) {
            announce(text, false);
        }
    }

    function installMessageHooks() {
        wrap('Window_Message', 'startMessage', function (original) {
            return function () {
                var result = original.apply(this, arguments);
                var self = this;
                window.setTimeout(function () {
                    announceMessage(self);
                }, 30);
                return result;
            };
        }, 'Window_Message.startMessage');

        wrap('Window_Message', 'processNormalCharacter', function (original) {
            return function (state) {
                var result = original.apply(this, arguments);
                try {
                    if (config.typewriterFallback && state && typeof state.text === 'string'
                        && typeof state.index === 'number' && state.index >= state.text.length) {
                        announce(state.text, false);
                    }
                } catch (error) {
                    warn('逐字兜底播报失败（不崩游戏）', error);
                }
                return result;
            };
        }, 'Window_Message.processNormalCharacter');

        wrap('Window_Message', 'convertEscapeCharacters', function (original) {
            return function () {
                var converted = original.apply(this, arguments);
                try {
                    this._gala11yConverted = converted;
                } catch (ignored) {
                    // 只做缓存，失败不影响原函数。
                }
                return converted;
            };
        }, 'Window_Message.convertEscapeCharacters');
    }

    // ---------------------------------------------------------------- 通用选择 / 选项

    function itemText(windowObject) {
        try {
            if (typeof windowObject.currentText === 'function') {
                var current = windowObject.currentText();
                if (current) {
                    return current;
                }
            }
            var index = (typeof windowObject.index === 'function') ? windowObject.index() : windowObject._index;
            if (typeof windowObject.itemText === 'function' && typeof index === 'number' && index >= 0) {
                var item = windowObject.itemText(index);
                if (item) {
                    return item;
                }
            }
            if (windowObject._list && typeof index === 'number' && index >= 0 && windowObject._list[index]) {
                var entry = windowObject._list[index];
                return entry && (entry.name || entry.symbol || '');
            }
        } catch (error) {
            onceWarn('item-text', '读取列表项失败：' + (error && error.message ? error.message : error));
        }
        return '';
    }

    function installSelectableHook() {
        wrap('Window_Selectable', 'select', function (original) {
            return function (index) {
                var result = original.apply(this, arguments);
                try {
                    if (typeof index === 'number' && index >= 0) {
                        if (this._gala11yLastIndex !== index) {
                            this._gala11yLastIndex = index;
                            var text = itemText(this);
                            if (text) {
                                announce(text, true);
                            }
                        }
                    } else {
                        this._gala11yLastIndex = -1;
                    }
                } catch (error) {
                    warn('列表选择播报失败（不崩游戏）', error);
                }
                return result;
            };
        }, 'Window_Selectable.select');
    }

    function choiceNames(windowObject) {
        var names = [];
        try {
            if (windowObject && windowObject._list) {
                for (var i = 0; i < windowObject._list.length; i++) {
                    var item = windowObject._list[i];
                    if (item && item.name) {
                        names.push(item.name);
                    }
                }
            }
            if (!names.length && window.$gameMessage && typeof window.$gameMessage.choices === 'function') {
                var raw = window.$gameMessage.choices();
                if (raw && raw.length) {
                    names = raw.slice(0);
                }
            }
        } catch (error) {
            onceWarn('choice-names', '读取选项失败：' + (error && error.message ? error.message : error));
        }
        return names;
    }

    function installChoiceHook() {
        if (!config.announceChoices) {
            return;
        }
        wrap('Window_ChoiceList', 'start', function (original) {
            return function () {
                var result = original.apply(this, arguments);
                var self = this;
                window.setTimeout(function () {
                    var names = choiceNames(self);
                    if (names.length) {
                        announce('选项：' + names.join('；') + '。用方向键选择，回车或数字键确认。', true);
                    }
                }, 30);
                return result;
            };
        }, 'Window_ChoiceList.start');
    }

    // ---------------------------------------------------------------- 名字框 / 地图名 / 存档

    function installNameBoxHooks() {
        wrap('Window_NameBox', 'setName', function (original) {
            return function (name) {
                var result = original.apply(this, arguments);
                try {
                    if (name) {
                        announce(name, true);
                    }
                } catch (error) {
                    warn('名字框播报失败（不崩游戏）', error);
                }
                return result;
            };
        }, 'Window_NameBox.setName');

        // MV 没有内置 Window_NameBox；部分插件提供 Window_Message.drawNameBox。
        wrap('Window_Message', 'drawNameBox', function (original) {
            return function (name) {
                var result = original.apply(this, arguments);
                try {
                    if (name) {
                        announce(name, true);
                    }
                } catch (error) {
                    warn('MV 名字框播报失败（不崩游戏）', error);
                }
                return result;
            };
        }, 'Window_Message.drawNameBox');
    }

    function installMapNameHook() {
        if (!config.announceMapName) {
            return;
        }
        wrap('Window_MapName', 'open', function (original) {
            return function () {
                var result = original.apply(this, arguments);
                try {
                    var name = (window.$gameMap && typeof window.$gameMap.displayName === 'function')
                        ? window.$gameMap.displayName()
                        : '';
                    if (name) {
                        announce('地图：' + name, false);
                    }
                } catch (error) {
                    warn('地图名播报失败（不崩游戏）', error);
                }
                return result;
            };
        }, 'Window_MapName.open');
    }

    function savefileText(index) {
        var id = index + 1;
        var text = '存档位 ' + id;
        try {
            var valid = true;
            if (window.DataManager && typeof window.DataManager.isThisGameFile === 'function') {
                valid = window.DataManager.isThisGameFile(id);
            }
            if (!valid) {
                return text + '：空';
            }
            if (window.DataManager && typeof window.DataManager.loadSavefileInfo === 'function') {
                var info = window.DataManager.loadSavefileInfo(id);
                if (info && typeof info.title === 'string' && info.title) {
                    text += '：' + info.title;
                }
            }
        } catch (error) {
            onceWarn('savefile-info', '读取存档信息失败：' + (error && error.message ? error.message : error));
        }
        return text;
    }

    function installSavefileHook() {
        if (!config.announceSaveFiles) {
            return;
        }
        wrapInherited('Window_SavefileList', 'Window_Selectable', 'select', function (index) {
            if (typeof index === 'number' && index >= 0) {
                announce(savefileText(index), true);
            }
        });
    }

    // ---------------------------------------------------------------- 战斗

    var battleDisplayMethods = [
        'displayAction', 'displayDamage', 'displayMiss', 'displayEvasion',
        'displayHpDamage', 'displayMpDamage', 'displayTpDamage', 'displayCritical',
        'displayFailure', 'displayCounter', 'displayReflection', 'displaySubstitute',
        'displayCurrentState', 'displayRegeneration', 'displayActionResults',
        'displayAffectedStatus', 'displayAutoAffectedStatus', 'displayChangedStates',
        'displayAddedStates', 'displayRemovedStates', 'displayChangedBuffs', 'displayBuffs'
    ];

    function announceLastBattleLine(windowObject) {
        try {
            var lines = windowObject && windowObject._lines;
            if (lines && lines.length) {
                var text = lines[lines.length - 1];
                if (text) {
                    announce(text, true);
                }
            }
        } catch (error) {
            warn('战斗日志播报失败（不崩游戏）', error);
        }
    }

    function installBattleHooks() {
        if (!config.announceBattle) {
            return;
        }
        wrap('Window_BattleLog', 'addText', function (original) {
            return function (text) {
                var result = original.apply(this, arguments);
                try {
                    if (text) {
                        announce(text, true);
                    }
                } catch (error) {
                    warn('战斗文本播报失败（不崩游戏）', error);
                }
                return result;
            };
        }, 'Window_BattleLog.addText');

        var install = function (methodName) {
            wrap('Window_BattleLog', methodName, function (original) {
                return function () {
                    var result = original.apply(this, arguments);
                    announceLastBattleLine(this);
                    return result;
                };
            }, 'Window_BattleLog.' + methodName);
        };
        for (var i = 0; i < battleDisplayMethods.length; i++) {
            install(battleDisplayMethods[i]);
        }
    }

    // ---------------------------------------------------------------- 滚动文本

    function installScrollTextHook() {
        wrap('Window_ScrollText', 'startMessage', function (original) {
            return function () {
                var result = original.apply(this, arguments);
                try {
                    if (typeof this._text === 'string' && this._text) {
                        announce(this._text, false);
                    }
                } catch (error) {
                    warn('滚动文本播报失败（不崩游戏）', error);
                }
                return result;
            };
        }, 'Window_ScrollText.startMessage');
    }

    // ---------------------------------------------------------------- 安装

    function installHooks() {
        try {
            installMessageHooks();
            installSelectableHook();
            installChoiceHook();
            installNameBoxHooks();
            installMapNameHook();
            installSavefileHook();
            installBattleHooks();
            installScrollTextHook();
        } catch (error) {
            warn('安装钩子时出错（游戏继续运行）', error);
        }
    }

    function boot() {
        ensureLayers();
        installHooks();
    }

    try {
        if (document.readyState === 'loading') {
            document.addEventListener('DOMContentLoaded', boot);
        } else {
            boot();
        }
    } catch (error) {
        warn('插件初始化失败（游戏继续运行）', error);
    }
})();
""";
}
