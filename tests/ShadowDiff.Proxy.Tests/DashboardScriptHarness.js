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
  // Only elements a browser can focus programmatically: links, buttons, form controls, summaries
  // and anything with a tabindex. Focus events bubble (focusout on the old element, then focusin).
  focus() {
    const focusable = ["a", "button", "select", "input", "textarea", "summary"].includes(this.localName) || this.hasAttribute("tabindex");
    if (!focusable || this.disabled) { return; }
    const doc = this.ownerDocument, previous = doc.activeElement;
    if (previous === this) { return; }
    if (previous && previous !== doc.body) { previous.dispatchEvent({ type: "focusout" }); }
    doc.activeElement = this;
    this.dispatchEvent({ type: "focusin" });
  }
  blur() {
    const doc = this.ownerDocument;
    if (doc.activeElement !== this) { return; }
    this.dispatchEvent({ type: "focusout" });
    doc.activeElement = doc.body;
  }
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
    this.readyState = "complete";
  }
  // Document-level events such as selectionchange and DOMContentLoaded.
  fire(type, extra = {}) { this._fire(Object.assign({ type, target: this }, extra)); }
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

const label = (env) => $(env, "#refresh-label").textContent;
const article = (env, key) => env.document.querySelectorAll("article[data-endpoint-key]").find((a) => a.getAttribute("data-endpoint-key") === key);
const row = (env, endpoint, key) => article(env, endpoint).querySelectorAll("tr[data-row-key]").find((r) => r.getAttribute("data-row-key") === key);

// Simulates a text selection inside the refreshed regions (or none). Pass fire to raise selectionchange.
function select(env, active, fire = false) {
  env.window.getSelection = () => (active
    ? { rangeCount: 1, isCollapsed: false, containsNode: () => true }
    : { rangeCount: 0, isCollapsed: true, containsNode: () => false });
  if (fire) { env.document.fire("selectionchange"); }
}

async function pollOnce(env, status = 200, page = "updated") {
  await env.advance(5000);
  const call = env.pendingCalls().at(-1);
  assert.ok(call, "expected a request in flight");
  call.respond(status, pages[page] ?? page);
  await env.advance(0);
  return call;
}

const scenarios = {
  async first_refresh_waits_one_interval_and_uses_same_origin_no_store() {
    const env = await boot();
    await env.advance(4999);
    assert.equal(env.calls.length, 0);
    await env.advance(1);
    assert.equal(env.calls.length, 1);
    const { url, init } = env.calls[0];
    assert.equal(url, "/shadowdiff");
    assert.equal(init.credentials, "same-origin");
    assert.equal(init.cache, "no-store");
    assert.equal(init.headers.Accept, "text/html");
  },

  async successful_refresh_updates_regions_but_keeps_shell() {
    const env = await boot();
    const header = $(env, "header.site-header"), pause = $(env, "#refresh-toggle"), mainEl = $(env, "#main");
    const before = snapshot(env);
    await pollOnce(env);
    assert.notEqual(snapshot(env), before);
    assert.match(snapshot(env), /2024-01-01 00:00:05 UTC/);
    assert.equal($(env, "header.site-header"), header);
    assert.equal($(env, "#refresh-toggle"), pause);
    assert.equal($(env, "#main"), mainEl);
    assert.equal(env.document.querySelectorAll("script").length, 2, "no scripts imported from the response");
    assert.equal(statusText(env), "", "successful refreshes are not announced");
    await env.advance(5000);
    assert.equal(env.calls.length, 2, "next request is scheduled after the previous one settles");
  },

  async only_one_request_in_flight_and_timeout_aborts_it() {
    const env = await boot();
    await env.advance(5000);
    await env.advance(14999);
    assert.equal(env.calls.length, 1);
    assert.ok(!env.calls[0].aborted);
    await env.advance(1);
    assert.ok(env.calls[0].aborted, "request aborted after 15 seconds");
    assert.equal(statusText(env), EN_ERROR);
    await env.advance(5000);
    assert.equal(env.calls.length, 2);
  },

  async pause_cancels_request_before_headers() {
    const env = await boot();
    const before = snapshot(env);
    await env.advance(5000);
    const call = env.calls[0];
    $(env, "#refresh-toggle").click();
    assert.ok(call.aborted, "pending request aborted on pause");
    call.respond(200, pages.updated);
    await env.advance(0);
    assert.equal(snapshot(env), before);
    assert.equal(statusText(env), "Automatic updates paused.");
    assert.equal($(env, "#refresh-toggle").textContent, "Resume updates");
    assert.equal($(env, "#refresh-toggle").getAttribute("aria-label"), "Resume updates");
    await env.advance(120000);
    assert.equal(env.calls.length, 1, "no polling while paused");
  },

  async pause_discards_response_whose_body_arrives_later() {
    const env = await boot();
    const before = snapshot(env);
    await env.advance(5000);
    const call = env.calls[0];
    call.respond(200, pages.updated, true);
    await env.advance(0);
    $(env, "#refresh-toggle").click();
    call.releaseText();
    await env.advance(0);
    assert.equal(snapshot(env), before, "late body must not replace content after pause");
    assert.equal(statusText(env), "Automatic updates paused.");
    $(env, "#refresh-toggle").click();
    assert.equal(statusText(env), "Automatic updates resumed.");
    await env.advance(0);
    assert.equal(env.calls.length, 2, "resume refreshes immediately");
    env.calls[1].respond(200, pages.updated);
    await env.advance(0);
    assert.notEqual(snapshot(env), before);
  },

  async authentication_failure_stops_polling_and_locks_controls() {
    const env = await boot();
    await pollOnce(env, 401, "");
    const pause = $(env, "#refresh-toggle");
    assert.equal(statusText(env), EN_AUTH);
    assert.equal($(env, "#refresh-status").getAttribute("data-tone"), "error");
    assert.ok(pause.disabled, "pause control disabled");
    assert.ok($(env, "#refresh-retry").hidden, "retry hidden");
    assert.equal($(env, "#refresh-label").textContent, "Automatic updates stopped");
    pause.click();
    pause.dispatchEvent({ type: "click" });
    $(env, "#refresh-retry").dispatchEvent({ type: "click" });
    assert.equal(statusText(env), EN_AUTH, "auth warning is preserved");
    await env.advance(300000);
    assert.equal(env.calls.length, 1, "no automatic retries after 401/403");
  },

  async forbidden_is_treated_as_authentication_failure() {
    const env = await boot();
    await pollOnce(env, 403, "");
    assert.equal(statusText(env), EN_AUTH);
    await env.advance(300000);
    assert.equal(env.calls.length, 1);
  },

  async failures_back_off_and_keep_last_snapshot() {
    const env = await boot();
    const before = snapshot(env);
    const delays = [];
    let last = 0;
    for (let i = 0; i < 5; i++) {
      for (let waited = 0; ; waited += 1000) {
        if (env.pendingCalls().length) { break; }
        assert.ok(waited <= 60000, "request expected");
        await env.advance(1000);
      }
      delays.push(env.now - last);
      env.pendingCalls()[0].respond(i === 0 ? 200 : 500, i === 0 ? "<html><body>login</body></html>" : "");
      await env.advance(0);
      last = env.now;
      assert.equal(statusText(env), EN_ERROR);
      assert.equal(snapshot(env), before);
      assert.equal($(env, "#refresh-retry").hidden, false);
    }
    assert.deepEqual(delays, [5000, 5000, 10000, 20000, 30000]);
  },

  async retry_recovery_moves_focus_to_pause_control() {
    const env = await boot();
    await pollOnce(env, 500, "");
    const retry = $(env, "#refresh-retry");
    retry.focus();
    retry.click();
    assert.equal(env.pendingCalls().length, 1, "retry fetches immediately");
    env.pendingCalls()[0].respond(200, pages.updated);
    await env.advance(0);
    assert.ok(retry.hidden);
    assert.equal(env.document.activeElement, $(env, "#refresh-toggle"), "focus moved to the permanent control");
    assert.equal(statusText(env), "Connection restored. The dashboard is up to date.");
    await env.advance(5000);
    assert.equal(env.calls.length, 3, "interval reset after recovery");
  },

  async retry_works_while_paused() {
    const env = await boot();
    await pollOnce(env, 500, "");
    $(env, "#refresh-toggle").click();
    $(env, "#refresh-retry").click();
    env.pendingCalls()[0].respond(200, pages.updated);
    await env.advance(0);
    assert.match(snapshot(env), /00:00:05/);
    await env.advance(120000);
    assert.equal(env.calls.length, 2, "still paused after a manual retry");
  },

  async refresh_preserves_endpoint_and_row_order() {
    const env = await boot();
    assert.deepEqual(endpointKeys(env), ["GET /a", "GET /b"]);
    assert.deepEqual(rowKeys(env, "GET /a"), ["$.x | ValueMismatch", "$.y | TypeMismatch"]);
    await pollOnce(env);
    assert.deepEqual(endpointKeys(env), ["GET /a", "GET /b", "GET /c"], "existing order kept, new endpoint appended");
    assert.deepEqual(rowKeys(env, "GET /a"), ["$.x | ValueMismatch", "$.y | TypeMismatch", "$.new | ExtraInShadow", "$ | ComparisonTruncated"]);
    const counts = env.document.querySelectorAll("article[data-endpoint-key]")[0].querySelector(".endpoint-counts").textContent;
    assert.match(counts, /^9 compared/, "content comes from the new snapshot");
    // A further refresh with the original server order still keeps what is on screen.
    await pollOnce(env, 200, "initial");
    assert.deepEqual(endpointKeys(env), ["GET /a", "GET /b"]);
    assert.deepEqual(rowKeys(env, "GET /a"), ["$.x | ValueMismatch", "$.y | TypeMismatch"]);
  },

  async focused_summary_does_not_block_refresh_and_keeps_focus() {
    const env = await boot();
    const before = snapshot(env);
    const summary = $(env, "details.pipeline-help").querySelector("summary");
    summary.focus();
    await pollOnce(env);
    assert.notEqual(snapshot(env), before, "focus inside the region no longer defers the update");
    const active = env.document.activeElement;
    assert.notEqual(active, summary, "content was replaced");
    assert.equal(active.tagName, "SUMMARY");
    assert.equal(active.parentNode.getAttribute("data-key"), "pipeline-help", "focus moved to the same control");
    assert.equal($(env, "#refresh-label").textContent, "Auto-refresh every 5s");
  },

  async focused_disclosure_that_disappears_defers_until_focus_moves() {
    const env = await boot();
    const before = snapshot(env);
    const summary = $(env, "details.example-long").querySelector("summary");
    summary.focus();
    assert.equal(env.document.activeElement, summary, "a summary is focusable");
    await pollOnce(env, 200, "shortened");
    assert.equal(snapshot(env), before, "update held while the vanishing disclosure has focus");
    assert.equal(env.document.activeElement, summary, "keyboard position kept");
    assert.equal(label(env), "Update on hold while focus is on an item that will change");
    assert.equal(statusText(env), "", "waiting is shown, not announced");
    $(env, "#refresh-toggle").focus();
    await env.advance(0);
    assert.match(snapshot(env), /00:00:05/, "held snapshot applied once focus moved");
    assert.equal(env.calls.length, 1, "without another request");
    assert.equal($(env, "details.example-long"), null, "the disclosure is gone");
    assert.equal(env.document.activeElement, $(env, "#refresh-toggle"));
    assert.equal(label(env), "Auto-refresh every 5s");
  },

  async focused_disclosure_leaving_by_blur_also_releases_update() {
    const env = await boot();
    const summary = $(env, "details.example-long").querySelector("summary");
    summary.focus();
    await pollOnce(env, 200, "shortened");
    assert.equal(label(env), "Update on hold while focus is on an item that will change");
    summary.blur();
    await env.advance(0);
    assert.match(snapshot(env), /00:00:05/);
    assert.equal(label(env), "Auto-refresh every 5s");
  },

  async text_selection_defers_update_and_shows_waiting_state() {
    const env = await boot();
    const before = snapshot(env);
    env.window.getSelection = () => ({ rangeCount: 1, isCollapsed: false, containsNode: () => true });
    await pollOnce(env);
    assert.equal(snapshot(env), before, "update deferred while text is selected");
    assert.equal($(env, "#refresh-label").textContent, "Update on hold while text is selected");
    assert.equal(statusText(env), "", "waiting is shown, not announced");
    env.window.getSelection = () => ({ rangeCount: 0, isCollapsed: true, containsNode: () => false });
    await pollOnce(env);
    assert.notEqual(snapshot(env), before);
    assert.equal($(env, "#refresh-label").textContent, "Auto-refresh every 5s");
  },

  async clearing_selection_applies_held_update_without_new_request() {
    const env = await boot();
    const before = snapshot(env);
    select(env, true);
    await pollOnce(env);
    assert.equal(snapshot(env), before);
    select(env, false, true);
    await env.advance(0);
    assert.match(snapshot(env), /00:00:05/, "applied on selectionchange");
    assert.equal(env.calls.length, 1);
    assert.equal(label(env), "Auto-refresh every 5s");
  },

  async paused_manual_retry_shows_waiting_and_completes_when_selection_clears() {
    const env = await boot();
    const before = snapshot(env);
    await pollOnce(env, 500, "");
    $(env, "#refresh-toggle").click();
    select(env, true);
    $(env, "#refresh-retry").click();
    env.pendingCalls()[0].respond(200, pages.updated);
    await env.advance(0);
    assert.equal(snapshot(env), before, "deferred while text is selected");
    assert.equal(label(env), "Update on hold while text is selected", "waiting shown even while paused");
    await env.advance(60000);
    select(env, false, true);
    await env.advance(0);
    assert.match(snapshot(env), /00:00:05/, "deferred manual update completed");
    assert.equal(label(env), "Updates paused");
    assert.ok($(env, "#refresh-retry").hidden);
    assert.equal(statusText(env), "Connection restored. The dashboard is up to date.");
    assert.equal($(env, "#refresh-toggle").textContent, "Resume updates", "polling stays paused");
    await env.advance(120000);
    assert.equal(env.calls.length, 2, "no polling while paused");
  },

  async paused_polling_drops_automatic_held_update() {
    const env = await boot();
    const before = snapshot(env);
    select(env, true);
    await pollOnce(env);
    $(env, "#refresh-toggle").click();
    assert.equal(label(env), "Updates paused");
    select(env, false, true);
    await env.advance(0);
    assert.equal(snapshot(env), before, "pausing discards the automatic update on hold");
  },

  async failure_clears_stale_waiting_label() {
    const env = await boot();
    select(env, true);
    await pollOnce(env);
    assert.equal(label(env), "Update on hold while text is selected");
    select(env, false);
    await pollOnce(env, 500, "");
    assert.equal(statusText(env), EN_ERROR);
    assert.equal(label(env), "Auto-refresh every 5s", "no waiting label once nothing is held");
    select(env, false, true);
    await env.advance(0);
    assert.doesNotMatch(snapshot(env), /00:00:05/, "the superseded snapshot is not applied later");
  },

  async retry_during_automatic_request_starts_fresh_request() {
    const env = await boot();
    await pollOnce(env, 500, "");
    await env.advance(5000);
    assert.equal(env.pendingCalls().length, 1, "automatic backoff request in flight");
    const automatic = env.pendingCalls()[0];
    $(env, "#refresh-retry").click();
    assert.ok(automatic.aborted, "automatic request replaced");
    assert.equal(env.calls.length, 3, "retry started a new request");
    env.calls[2].respond(200, pages.updated);
    await env.advance(0);
    assert.match(snapshot(env), /00:00:05/);
    assert.equal(statusText(env), "Connection restored. The dashboard is up to date.");
  },

  async open_disclosures_survive_refresh() {
    const env = await boot();
    const details = $(env, "details.example-long");
    details.open = true;
    details.dispatchEvent({ type: "toggle" });
    const help = $(env, "details.pipeline-help");
    help.open = true;
    help.dispatchEvent({ type: "toggle" });
    await pollOnce(env);
    assert.notEqual($(env, "details.example-long"), details, "content was replaced");
    assert.ok($(env, "details.example-long").open);
    assert.ok($(env, "details.pipeline-help").open);
  },

  async disclosure_opened_before_its_toggle_event_stays_open() {
    const env = await boot();
    const details = $(env, "details.example-long");
    details.open = true;
    await pollOnce(env);
    assert.notEqual($(env, "details.example-long"), details, "content was replaced");
    assert.ok($(env, "details.example-long").open, "open state read from the DOM before replacement");
    details.dispatchEvent({ type: "toggle" });
    const current = $(env, "details.example-long");
    current.open = false;
    await pollOnce(env);
    assert.ok(!$(env, "details.example-long").open, "a close that has not been reported yet is kept too");
  },

  async scroll_anchor_keeps_row_midway_through_endpoint() {
    const env = await boot("initial", { layout: true });
    const target = row(env, "GET /a", "$.y | TypeMismatch");
    env.window.scrollY = target.getBoundingClientRect().top - 5;
    assert.ok(article(env, "GET /a").getBoundingClientRect().bottom <= 0, "endpoint heading scrolled away");
    assert.ok(row(env, "GET /a", "$.x | ValueMismatch").getBoundingClientRect().bottom <= 0, "preceding row above the viewport");
    assert.equal(target.getBoundingClientRect().top, 5);
    await pollOnce(env);
    const after = row(env, "GET /a", "$.y | TypeMismatch");
    assert.notEqual(after, target, "content was replaced");
    assert.equal(after.getBoundingClientRect().top, 5, "the visible row stays where it was");
  },

  async scroll_anchor_compensates_for_inserted_content() {
    const env = await boot("initial", { layout: true });
    const topOf = (key) => env.document.querySelectorAll("article[data-endpoint-key]")
      .find((a) => a.getAttribute("data-endpoint-key") === key).getBoundingClientRect().top;
    const before = topOf("GET /a");
    await pollOnce(env);
    assert.ok(env.window.scrollY > 0, "scroll adjusted for the new banner above");
    assert.equal(topOf("GET /a"), before);
  },

  async inline_script_in_refreshed_region_is_not_imported() {
    const env = await boot();
    await pollOnce(env, 200, "scripted");
    assert.match(snapshot(env), /00:00:05/);
    assert.equal(env.document.querySelectorAll("script").length, 2, "script element stripped from the response");
    assert.equal($(env, '[data-refresh="content"]').querySelector("script"), null);
  },

  async hidden_document_skips_polling() {
    const env = await boot();
    env.document.hidden = true;
    await env.advance(20000);
    assert.equal(env.calls.length, 0);
    env.document.hidden = false;
    await env.advance(5000);
    assert.equal(env.calls.length, 1);
  },

  async invalid_snapshot_is_an_error() {
    const env = await boot();
    const before = snapshot(env);
    await pollOnce(env, 200, "<html><body><main id=\"main\"></main></body></html>");
    assert.equal(snapshot(env), before);
    assert.equal(statusText(env), EN_ERROR);
  },

  async saved_bengali_hides_page_until_translated() {
    const env = createEnvironment(pages.initial, { storage: { "ie.lang": "bn" } });
    env.run(input.bootstrap);
    assert.equal(env.document.documentElement.getAttribute("lang"), "bn");
    assert.ok(env.document.documentElement.classList.contains("i18n-pending"), "hidden before translation");
    env.run(input.main);
    assert.ok(!env.document.documentElement.classList.contains("i18n-pending"), "shown after translation");
    assert.equal($(env, "title").textContent, "রেসপন্স তুলনা · ShadowDiff");
    assert.equal($(env, "#page-title").textContent, "রেসপন্স তুলনা");
    await pollOnce(env);
    assert.equal($(env, '[data-i18n="endpoints.title"]').textContent, "এন্ডপয়েন্ট", "refreshed content translated");
    assert.equal($(env, "code.kind-enum").textContent, "ValueMismatch", "enum names stay English");
  },

  async bootstrap_failsafe_reveals_page_without_body_script() {
    const env = createEnvironment(pages.initial, { storage: { "ie.lang": "bn" } });
    env.run(input.bootstrap);
    await env.advance(2999);
    assert.ok(env.document.documentElement.classList.contains("i18n-pending"));
    await env.advance(1);
    assert.ok(!env.document.documentElement.classList.contains("i18n-pending"));
  },

  async bengali_guard_timer_starts_after_parsing() {
    const env = createEnvironment(pages.initial, { storage: { "ie.lang": "bn" } });
    env.document.readyState = "loading";
    env.run(input.bootstrap);
    await env.advance(10000);
    assert.ok(env.document.documentElement.classList.contains("i18n-pending"), "slow parse keeps English hidden");
    env.document.readyState = "interactive";
    env.document.fire("DOMContentLoaded");
    await env.advance(2999);
    assert.ok(env.document.documentElement.classList.contains("i18n-pending"));
    await env.advance(1);
    assert.ok(!env.document.documentElement.classList.contains("i18n-pending"), "revealed even without the body script");
  },

  async bengali_limit_notice_fills_shown_and_total_counts() {
    const env = await boot("capped", { storage: { "ie.lang": "bn" } });
    assert.equal($(env, '[data-i18n="limit.endpoints"]').textContent, "120টি এন্ডপয়েন্টের মধ্যে 100টি দেখানো হচ্ছে।");
    assert.equal($(env, '[data-i18n="limit.title"]').textContent, "স্ন্যাপশটের কেবল একটি অংশ দেখানো হচ্ছে");
    const select = $(env, "#language");
    select.value = "en";
    select.dispatchEvent({ type: "change" });
    assert.equal($(env, '[data-i18n="limit.endpoints"]').textContent, "Showing 100 of 120 endpoints.");
  },

  async english_default_never_hides_page() {
    const env = createEnvironment(pages.initial);
    env.run(input.bootstrap);
    assert.equal(env.document.documentElement.getAttribute("lang"), "en");
    assert.ok(!env.document.documentElement.classList.contains("i18n-pending"));
  },

  async language_switch_persists_and_restores_english() {
    const env = await boot();
    const select = $(env, "#language");
    select.value = "bn";
    select.dispatchEvent({ type: "change" });
    assert.equal(env.storage.get("ie.lang"), "bn");
    assert.equal($(env, "#refresh-toggle").getAttribute("aria-label"), "হালনাগাদ থামান");
    select.value = "en";
    select.dispatchEvent({ type: "change" });
    assert.equal($(env, "#page-title").textContent, "Response comparisons");
    assert.equal($(env, "title").textContent, "Response comparisons · ShadowDiff");
  },

  async storage_clear_resets_language_and_theme() {
    const env = await boot("initial", { storage: { "ie.lang": "bn", "ie.theme": "dark" } });
    const html = env.document.documentElement;
    assert.equal(html.getAttribute("lang"), "bn");
    assert.equal(html.getAttribute("data-theme"), "dark");
    env.storage.clear();
    env.window._fire({ type: "storage", key: null, oldValue: null, newValue: null });
    assert.equal(html.getAttribute("lang"), "en");
    assert.equal(html.getAttribute("data-theme"), "light", "theme from the (light) OS preference");
    assert.equal($(env, "#language").value, "en");
    assert.equal($(env, "#theme-toggle").getAttribute("aria-pressed"), "false");
    assert.equal($(env, "#page-title").textContent, "Response comparisons");
  },

  async theme_toggle_persists_choice() {
    const env = await boot();
    const toggle = $(env, "#theme-toggle");
    assert.equal(env.document.documentElement.getAttribute("data-theme"), "light");
    toggle.click();
    assert.equal(env.document.documentElement.getAttribute("data-theme"), "dark");
    assert.equal(toggle.getAttribute("aria-pressed"), "true");
    assert.equal(env.storage.get("ie.theme"), "dark");
  }
};

(async () => {
  if (listOnly) { console.log(Object.keys(scenarios).join("\n")); return; }
  const name = process.argv[3];
  const selected = name ? [name] : Object.keys(scenarios);
  let failed = 0;
  for (const s of selected) {
    if (!scenarios[s]) { console.error("Unknown scenario: " + s); process.exitCode = 2; return; }
    try {
      await scenarios[s]();
      console.log("PASS " + s);
    } catch (e) {
      failed++;
      console.error("FAIL " + s + "\n" + (e && e.stack || e));
    }
  }
  process.exitCode = failed ? 1 : 0;
})();
