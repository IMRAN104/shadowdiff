// Executable tests for the dashboard's static scripts (DashboardScript.Bootstrap and .Main).
//
// Run by DashboardTests through `node DashboardScriptHarness.js <input.json> <scenario>`. The input file
// holds both scripts and server-rendered pages produced by DashboardRenderer. The harness supplies a
// small DOM (just what the scripts use), fake timers and a controllable fetch, runs the real script text
// in a vm context and checks the refresh state machine. No npm packages are required.
"use strict";

const assert = require("node:assert/strict");
const fs = require("node:fs");
const vm = require("node:vm");

// ---- Minimal DOM -----------------------------------------------------------------------------------

const VOID = new Set(["area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr"]);
const RAW = new Set(["script", "style"]);
const ENTITIES = { amp: "&", lt: "<", gt: ">", quot: "\"", apos: "'", hellip: "\u2026", mdash: "\u2014", copy: "\u00a9", nbsp: "\u00a0" };

function decode(text) {
  return text.replace(/&(#x[0-9a-fA-F]+|#[0-9]+|[a-zA-Z]+);/g, (m, e) => {
    if (e[0] === "#") { return String.fromCodePoint(e[1] === "x" || e[1] === "X" ? parseInt(e.slice(2), 16) : parseInt(e.slice(1), 10)); }
    return Object.prototype.hasOwnProperty.call(ENTITIES, e) ? ENTITIES[e] : m;
  });
}

class EventTarget {
  constructor() { this._listeners = new Map(); }
  addEventListener(type, fn) {
    if (!this._listeners.has(type)) { this._listeners.set(type, []); }
    this._listeners.get(type).push(fn);
  }
  removeEventListener() { }
  _fire(event) { (this._listeners.get(event.type) || []).slice().forEach((fn) => fn.call(this, event)); }
}

class Text {
  constructor(data) { this.nodeType = 3; this.data = data; this.parentNode = null; }
  get textContent() { return this.data; }
  clone() { return new Text(this.data); }
}

class Element extends EventTarget {
  constructor(tag, doc) {
    super();
    this.nodeType = 1;
    this.localName = tag;
    this.tagName = tag.toUpperCase();
    this.attrs = new Map();
    this.childNodes = [];
    this.parentNode = null;
    this.ownerDocument = doc;
  }
  get children() { return this.childNodes.filter((n) => n.nodeType === 1); }
  get id() { return this.getAttribute("id") || ""; }
  getAttribute(n) { return this.attrs.has(n) ? this.attrs.get(n) : null; }
  setAttribute(n, v) { this.attrs.set(n, String(v)); }
  hasAttribute(n) { return this.attrs.has(n); }
  removeAttribute(n) { this.attrs.delete(n); }
  _flag(n, v) { if (v) { this.setAttribute(n, ""); } else { this.removeAttribute(n); } }
  get hidden() { return this.hasAttribute("hidden"); }
  set hidden(v) { this._flag("hidden", v); }
  get disabled() { return this.hasAttribute("disabled"); }
  set disabled(v) { this._flag("disabled", v); }
  get open() { return this.hasAttribute("open"); }
  set open(v) { this._flag("open", v); }
  get classList() {
    const el = this;
    const list = () => (el.getAttribute("class") || "").split(/\s+/).filter(Boolean);
    return {
      contains: (c) => list().includes(c),
      add: (c) => { if (!list().includes(c)) { el.setAttribute("class", list().concat(c).join(" ")); } },
      remove: (c) => { el.setAttribute("class", list().filter((x) => x !== c).join(" ")); }
    };
  }
  get textContent() { return this.childNodes.map((n) => n.textContent).join(""); }
  set textContent(v) { this.childNodes.forEach((n) => { n.parentNode = null; }); this.childNodes = []; this.appendChild(new Text(String(v))); }
  set innerHTML(html) {
    this.childNodes = [];
    parseInto(this, html, this.ownerDocument);
  }
  appendChild(node) {
    if (node.parentNode) { node.parentNode._removeChild(node); }
    node.parentNode = this;
    this.childNodes.push(node);
    return node;
  }
  _removeChild(node) {
    const i = this.childNodes.indexOf(node);
    if (i >= 0) { this.childNodes.splice(i, 1); }
    node.parentNode = null;
  }
  remove() { if (this.parentNode) { this.parentNode._removeChild(this); } }
  replaceWith(node) {
    const parent = this.parentNode;
    if (node.parentNode) { node.parentNode._removeChild(node); }
    const i = parent.childNodes.indexOf(this);
    parent.childNodes[i] = node;
    node.parentNode = parent;
    this.parentNode = null;
    const doc = this.ownerDocument;
    if (doc && doc.activeElement && this.contains(doc.activeElement)) { doc.activeElement = doc.body; }
  }
  contains(other) {
    for (let n = other; n; n = n.parentNode) { if (n === this) { return true; } }
    return false;
  }
  closest(selector) {
    for (let n = this; n && n.nodeType === 1; n = n.parentNode) { if (matches(n, selector)) { return n; } }
    return null;
  }
  querySelectorAll(selector) {
    const out = [];
    const walk = (el) => el.children.forEach((c) => { if (matches(c, selector)) { out.push(c); } walk(c); });
    walk(this);
    return out;
  }
  querySelector(selector) { return this.querySelectorAll(selector)[0] || null; }
  focus() { this.ownerDocument.activeElement = this; }
  click() {
    if (this.disabled) { return; }
    this.dispatchEvent({ type: "click" });
  }
  dispatchEvent(event) {
    event.target = this;
    for (let n = this; n; n = n.parentNode) { if (n._fire) { n._fire(event); } }
  }
  getBoundingClientRect() {
    const doc = this.ownerDocument;
    return doc && doc.layout ? doc.layout(this) : { top: 0, bottom: 0, left: 0, right: 0, width: 0, height: 0 };
  }
  clone() {
    const el = new Element(this.localName, this.ownerDocument);
    this.attrs.forEach((v, k) => el.attrs.set(k, v));
    this.childNodes.forEach((c) => el.appendChild(c.clone()));
    return el;
  }
}

function adopt(node, doc) {
  if (node.nodeType === 1) { node.ownerDocument = doc; node.childNodes.forEach((c) => adopt(c, doc)); }
  return node;
}

// Compound selectors (tag, #id, .class, [attr], [attr="value"]) joined by commas; enough for the script.
function matches(el, selector) {
  return selector.split(",").some((part) => {
    const re = /^([a-zA-Z][\w-]*)?((?:[.#][\w-]+|\[[\w-]+(?:=(?:"[^"]*"|'[^']*'))?\])*)$/;
    const m = re.exec(part.trim());
    if (!m) { throw new Error("Unsupported selector: " + part); }
    if (m[1] && el.localName !== m[1].toLowerCase()) { return false; }
    const tokens = m[2].match(/[.#][\w-]+|\[[^\]]+\]/g) || [];
    return tokens.every((t) => {
      if (t[0] === ".") { return el.classList.contains(t.slice(1)); }
      if (t[0] === "#") { return el.getAttribute("id") === t.slice(1); }
      const a = /^\[([\w-]+)(?:=(?:"([^"]*)"|'([^']*)'))?\]$/.exec(t);
      if (!el.hasAttribute(a[1])) { return false; }
      const want = a[2] !== undefined ? a[2] : a[3];
      return want === undefined || el.getAttribute(a[1]) === want;
    });
  });
}

function parseInto(root, html, doc) {
  const stack = [root];
  const top = () => stack[stack.length - 1];
  let i = 0;
  while (i < html.length) {
    if (html.startsWith("<!--", i)) { i = html.indexOf("-->", i) + 3; continue; }
    if (html.startsWith("<!", i)) { i = html.indexOf(">", i) + 1; continue; }
    if (html.startsWith("</", i)) {
      const end = html.indexOf(">", i);
      const name = html.slice(i + 2, end).trim().toLowerCase();
      for (let s = stack.length - 1; s > 0; s--) {
        if (stack[s].localName === name) { stack.length = s; break; }
      }
      i = end + 1;
      continue;
    }
    if (html[i] === "<" && /[a-zA-Z]/.test(html[i + 1] || "")) {
      const m = /^<([a-zA-Z][\w-]*)/.exec(html.slice(i, i + 64));
      const el = new Element(m[1].toLowerCase(), doc);
      i += m[0].length;
      const attr = /^\s*([^\s"'>\/=]+)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'=<>`]+)))?/y;
      let selfClosing = false;
      for (;;) {
        const rest = html.slice(i, i + 4096);
        const close = /^\s*(\/?)>/.exec(rest);
        if (close) { selfClosing = close[1] === "/"; i += close[0].length; break; }
        attr.lastIndex = 0;
        const a = attr.exec(rest);
        if (!a) { throw new Error("Bad tag near: " + rest.slice(0, 80)); }
        const value = a[2] !== undefined ? a[2] : a[3] !== undefined ? a[3] : a[4] !== undefined ? a[4] : "";
        el.attrs.set(a[1].toLowerCase(), decode(value));
        i += a[0].length;
      }
      top().appendChild(el);
      if (RAW.has(el.localName)) {
        const end = html.indexOf("</" + el.localName, i);
        el.appendChild(new Text(html.slice(i, end)));
        i = html.indexOf(">", end) + 1;
      } else if (!selfClosing && !VOID.has(el.localName)) {
        stack.push(el);
      }
      continue;
    }
    const next = html.indexOf("<", i + 1);
    const end = next < 0 ? html.length : next;
    top().appendChild(new Text(decode(html.slice(i, end))));
    i = end;
  }
}

class Document extends EventTarget {
  constructor(html) {
    super();
    const fragment = new Element("#document", this);
    parseInto(fragment, html, this);
    this.documentElement = fragment.querySelector("html");
    this.documentElement.parentNode = this;
    this.head = this.documentElement.querySelector("head");
    this.body = this.documentElement.querySelector("body");
    this.activeElement = this.body;
    this.hidden = false;
    this.layout = null;
  }
  getElementById(id) { return this.querySelector('[id="' + id + '"]'); }
  querySelectorAll(selector) {
    const all = this.documentElement.querySelectorAll(selector);
    return matches(this.documentElement, selector) ? [this.documentElement].concat(all) : all;
  }
  querySelector(selector) { return this.querySelectorAll(selector)[0] || null; }
  importNode(node) { return adopt(node.clone(), this); }
}

// ---- Environment: fake timers, fetch and storage -------------------------------------------------

function flush() {
  let p = Promise.resolve();
  for (let i = 0; i < 25; i++) { p = p.then(() => new Promise((r) => setImmediate(r))); }
  return p;
}

function createEnvironment(html, options = {}) {
  const document = new Document(html);
  let now = 0, nextId = 1;
  const timers = new Map();
  const calls = [];
  const storage = new Map(Object.entries(options.storage || {}));

  const window = {
    document,
    innerHeight: 1_000_000,
    scrollY: 0,
    localStorage: {
      getItem: (k) => (storage.has(k) ? storage.get(k) : null),
      setItem: (k, v) => storage.set(k, String(v))
    },
    matchMedia: () => ({ matches: false, addEventListener() { } }),
    setTimeout: (fn, ms) => { const id = nextId++; timers.set(id, { at: now + (ms || 0), fn, id }); return id; },
    clearTimeout: (id) => timers.delete(id),
    getSelection: () => ({ rangeCount: 0, isCollapsed: true, containsNode: () => false }),
    scrollBy: (x, y) => { window.scrollY += y; },
    AbortController,
    DOMParser: class { parseFromString(text) { return new Document(text); } },
    fetch: (url, init) => new Promise((resolve, reject) => {
      const call = { url, init, settled: false, aborted: false };
      call.respond = (status, body, delayText) => {
        if (call.settled) { return; }
        call.settled = true;
        let releaseText;
        const text = delayText ? new Promise((r) => { releaseText = () => r(body); }) : Promise.resolve(body);
        call.releaseText = () => releaseText && releaseText();
        resolve({ status, ok: status >= 200 && status < 300, text: () => text });
      };
      if (init && init.signal) {
        init.signal.addEventListener("abort", () => {
          call.aborted = true;
          if (!call.settled) { call.settled = true; reject(new Error("AbortError")); }
        });
      }
      calls.push(call);
    })
  };
  window.window = window;
  window.addEventListener = EventTarget.prototype.addEventListener;
  window._listeners = new Map();
  window._fire = EventTarget.prototype._fire;
  const context = vm.createContext(window);

  // Layout model for scroll anchoring: every element is 10px tall, stacked in document order.
  if (options.layout) {
    document.layout = (el) => {
      const order = [document.documentElement].concat(document.documentElement.querySelectorAll("[class], [data-row-key], [id]"));
      const top = order.indexOf(el) * 10 - window.scrollY;
      return { top, bottom: top + 10, left: 0, right: 0, width: 0, height: 10 };
    };
  }

  return {
    window,
    document,
    calls,
    storage,
    run(code) { vm.runInContext(code, context); },
    get now() { return now; },
    pendingCalls: () => calls.filter((c) => !c.settled),
    async advance(ms) {
      const end = now + ms;
      for (;;) {
        await flush();
        let due = null;
        timers.forEach((t) => { if (t.at <= end && (!due || t.at < due.at || (t.at === due.at && t.id < due.id))) { due = t; } });
        if (!due) { break; }
        timers.delete(due.id);
        now = due.at;
        due.fn();
      }
      now = end;
      await flush();
    }
  };
}

// ---- Scenarios -------------------------------------------------------------------------------------

const listOnly = process.argv[2] === "--list";
const input = listOnly ? null : JSON.parse(fs.readFileSync(process.argv[2], "utf8"));
const pages = input ? input.pages : {};
const EN_ERROR = "Couldn\u2019t update the dashboard. Showing the last successful snapshot.";
const EN_AUTH = "Dashboard access required. Reload the page to sign in again.";

async function boot(page = "initial", options = {}) {
  const env = createEnvironment(pages[page], options);
  env.run(input.bootstrap);
  env.run(input.main);
  await env.advance(0);
  return env;
}

const $ = (env, sel) => env.document.querySelector(sel);
const snapshot = (env) => $(env, '[data-refresh="snapshot"]').textContent;
const statusText = (env) => $(env, "#refresh-status").textContent;
const endpointKeys = (env) => env.document.querySelectorAll("article[data-endpoint-key]").map((a) => a.getAttribute("data-endpoint-key"));
const rowKeys = (env, endpoint) => env.document.querySelectorAll("article[data-endpoint-key]")
  .find((a) => a.getAttribute("data-endpoint-key") === endpoint)
  .querySelectorAll("tr[data-row-key]").map((r) => r.getAttribute("data-row-key"));

async function pollOnce(env, status = 200, page = "updated") {
  await env.advance(5000);
  const call = env.pendingCalls().at(-1);
