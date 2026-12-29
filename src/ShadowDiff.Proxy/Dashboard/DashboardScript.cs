namespace ShadowDiff.Proxy.Dashboard;

/// <summary>
/// Static scripts for the dashboard: a head bootstrap that applies the saved theme and language before
/// first paint, and a body script for the theme toggle, the English/Bengali switch and pausable
/// progressive refresh. Neither contains interpolated values, so traffic can never reach JavaScript;
/// the refresh interval is read from the server-rendered <c>data-refresh-seconds</c> attribute.
/// </summary>
internal static class DashboardScript
{
    /// <summary>
    /// Runs synchronously in <c>&lt;head&gt;</c> before the stylesheet: marks the document as scripted and
    /// sets <c>data-theme</c> (from <c>ie.theme</c> or the OS preference) and <c>lang</c> (from <c>ie.lang</c>).
    /// </summary>
    public const string Bootstrap = """
        (function () {
          var root = document.documentElement, theme = null, lang = null;
          root.classList.add("js");
          try {
            theme = window.localStorage.getItem("ie.theme");
            lang = window.localStorage.getItem("ie.lang");
          } catch (e) { }
          if (theme !== "light" && theme !== "dark") {
            theme = window.matchMedia && window.matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light";
          }
          root.setAttribute("data-theme", theme);
          root.setAttribute("lang", lang === "bn" ? "bn" : "en");
          if (lang === "bn") {
            // Hide the English server render until the body script has translated it. The timer is a
            // safety net in case that script never runs. It starts only once parsing has finished
            // (DOMContentLoaded), because the body script runs just before then: on a slow response
            // a timer started here could expire mid-parse and expose English under lang="bn".
            // DOMContentLoaded fires even if the body script throws, so the page is always revealed.
            root.classList.add("i18n-pending");
            var arm = function () {
              window.setTimeout(function () { root.classList.remove("i18n-pending"); }, 3000);
            };
            if (document.readyState === "loading") { document.addEventListener("DOMContentLoaded", arm); } else { arm(); }
          }
        })();
        """;

    /// <summary>Theme toggle, language switch and progressive refresh, emitted at the end of <c>&lt;body&gt;</c>.</summary>
    public const string Main = """
        (function () {
          "use strict";

          var root = document.documentElement;
          var main = document.getElementById("main");
          if (!main) { root.classList.remove("i18n-pending"); return; }

          // English strings the script itself sets. Server-rendered English is cached from the DOM.
          var EN = {
            "refresh.auto": "Auto-refresh every {n}s",
            "refresh.paused": "Updates paused",
            "refresh.pause": "Pause updates",
            "refresh.resume": "Resume updates",
            "refresh.stopped": "Automatic updates stopped",
            "refresh.waiting": "Update on hold while text is selected",
            "refresh.waitingFocus": "Update on hold while focus is on an item that will change",
            "status.error": "Couldn\u2019t update the dashboard. Showing the last successful snapshot.",
            "status.auth": "Dashboard access required. Reload the page to sign in again.",
            "status.paused": "Automatic updates paused.",
            "status.resumed": "Automatic updates resumed.",
            "status.recovered": "Connection restored. The dashboard is up to date."
          };

          // Bengali interface text. Enum names, JSON paths, endpoints, numbers and UTC timestamps stay in English.
          var BN = {
            "doc.title": "রেসপন্স তুলনা · ShadowDiff",
            "skip": "মূল বিষয়বস্তুতে যান",
            "brand.portfolio": "Imran Emon-এর পোর্টফোলিও",
            "nav.main": "প্রধান নেভিগেশন",
            "nav.diagnostics": "ডায়াগনস্টিকস",
            "nav.json": "JSON দেখুন",
            "language": "ভাষা",
            "theme.dark": "ডার্ক মোড",
            "title": "রেসপন্স তুলনা",
            "intro": "ShadowDiff আপনার লিগ্যাসি API (primary) এবং তার রিরাইট (shadow)-এর রেসপন্স তুলনা করে। ক্লায়েন্টরা লিগ্যাসি রেসপন্সই পায়, আর রিরাইটটি পটভূমিতে যাচাই করা হয়।",
            "snapshot.updated": "সর্বশেষ হালনাগাদ",
            "refresh.auto": "প্রতি {n} সেকেন্ডে স্বয়ংক্রিয় হালনাগাদ",
            "refresh.paused": "হালনাগাদ থামানো আছে",
            "refresh.pause": "হালনাগাদ থামান",
            "refresh.resume": "হালনাগাদ চালু করুন",
            "refresh.stopped": "স্বয়ংক্রিয় হালনাগাদ বন্ধ",
            "refresh.waiting": "লেখা নির্বাচিত থাকায় হালনাগাদ অপেক্ষায় আছে",
            "refresh.waitingFocus": "পরিবর্তন হবে এমন একটি অংশে ফোকাস থাকায় হালনাগাদ অপেক্ষায় আছে",
            "refresh.retry": "আবার চেষ্টা করুন",
            "status.error": "ড্যাশবোর্ড হালনাগাদ করা যায়নি। সর্বশেষ সফল স্ন্যাপশট দেখানো হচ্ছে।",
            "status.auth": "ড্যাশবোর্ডে প্রবেশাধিকার প্রয়োজন। আবার সাইন ইন করতে পেজটি রিলোড করুন।",
            "status.paused": "স্বয়ংক্রিয় হালনাগাদ থামানো হয়েছে।",
            "status.resumed": "স্বয়ংক্রিয় হালনাগাদ আবার চালু হয়েছে।",
            "status.recovered": "সংযোগ ফিরে এসেছে। ড্যাশবোর্ড এখন হালনাগাদ।",
            "summary.title": "সারসংক্ষেপ",
            "summary.comparisons": "তুলনা",
            "summary.stoppedEarly": "{n}টি আগেই থেমে গেছে",
            "summary.diffs": "পাওয়া পার্থক্য",
            "summary.diffsSub": "সব তুলনা মিলিয়ে",
            "summary.endpoints": "ড্রিফটসহ এন্ডপয়েন্ট",
            "summary.endpointsSub": "রেকর্ড করা এন্ডপয়েন্টের মধ্যে",
            "summary.noEndpoints": "এখনও কোনো এন্ডপয়েন্ট নেই",
            "summary.failed": "ব্যর্থ জব",
            "summary.failedSub": "শ্যাডো প্রক্রিয়াকরণের ত্রুটি",
            "pipeline.title": "পাইপলাইনের অবস্থা",
            "pipeline.description": "পটভূমির তুলনা প্রক্রিয়ায় রিকোয়েস্টগুলো কীভাবে এগোয়।",
            "queue.label": "কিউ",
            "queue.nearlyFull": "কিউ প্রায় পূর্ণ",
            "queue.full": "কিউ পূর্ণ",
            "queue.unavailable": "কিউয়ের ধারণক্ষমতা জানা নেই",
            "group.processing": "প্রক্রিয়াকরণ",
            "group.skipped": "বাদ দেওয়া",
            "group.exceptions": "ব্যতিক্রম",
            "metric.enqueued": "কিউতে যোগ হয়েছে",
            "metric.completed": "সম্পন্ন",
            "metric.stoppedEarly": "আগেই থেমেছে",
            "metric.nonIdempotent": "নন-আইডেমপোটেন্ট মেথড",
            "metric.oversize": "বডি অতিরিক্ত বড়",
            "metric.nonJson": "JSON নয় বা এনকোড করা রেসপন্স",
            "metric.dropped": "বাদ পড়েছে · কিউ পূর্ণ",
            "metric.failed": "ব্যর্থ জব",
            "metric.rejected": "স্টোরেজ সীমার কারণে প্রত্যাখ্যাত",
            "help.summary": "এই কাউন্টারগুলো কীভাবে কাজ করে",
            "help.completed": "সম্পন্ন জবগুলো তুলনার শেষ পর্যন্ত পৌঁছেছে। আগেই থেমেছে মানে তুলনাটি একটি নির্ধারিত সীমায় পৌঁছেছে, তাই আরও পার্থক্য থাকতে পারে।",
            "help.skipped": "তুলনার নিয়ম পূরণ করে না এমন রিকোয়েস্ট বা রেসপন্স ShadowDiff বাদ দেয়। কিউ পূর্ণ থাকলে জব বাদ পড়ে। ব্যর্থ জবগুলোর প্রক্রিয়াকরণ শেষ করা যায়নি।",
            "help.storage": "স্টোরেজ সীমার কারণে কিছু এন্ডপয়েন্ট বা পার্থক্যের বিবরণ রেকর্ড না-ও হতে পারে।",
            "banner.storageTitle": "কিছু বিবরণ সংরক্ষণ করা যায়নি",
            "banner.storageBody.one": "স্টোরেজ সীমায় পৌঁছানোয় {n}টি রেকর্ড প্রত্যাখ্যাত হয়েছে। এন্ডপয়েন্টের বিবরণ অসম্পূর্ণ হতে পারে।",
            "banner.storageBody.other": "স্টোরেজ সীমায় পৌঁছানোয় {n}টি রেকর্ড প্রত্যাখ্যাত হয়েছে। এন্ডপয়েন্টের বিবরণ অসম্পূর্ণ হতে পারে।",
            "banner.incompleteTitle": "কিছু তুলনা অসম্পূর্ণ",
            "banner.incompleteBody.one": "{n}টি তুলনা নির্ধারিত সীমায় পৌঁছেছে। আরও পার্থক্য থাকতে পারে।",
            "banner.incompleteBody.other": "{n}টি তুলনা নির্ধারিত সীমায় পৌঁছেছে। আরও পার্থক্য থাকতে পারে।",
            "banner.cleanTitle": "কোনো ড্রিফট পাওয়া যায়নি",
            "banner.cleanBody": "নির্ধারিত নিয়ম অনুযায়ী রেকর্ড করা সব তুলনা মিলে গেছে।",
            "endpoints.title": "এন্ডপয়েন্ট",
            "endpoints.description": "ড্রিফট মানে রিরাইট লিগ্যাসি API থেকে ভিন্ন ফল দিয়েছে।",
            "examples.off": "উদাহরণ বন্ধ",
            "examples.offBody": "রেসপন্সের মান সংরক্ষণ করা হয় না। পাথ, পার্থক্যের ধরন ও সংখ্যা দেখা যাবে।",
            "examples.on": "উদাহরণ চালু",
            "examples.onBody": "প্রতিটি পার্থক্যের সর্বশেষ সংরক্ষিত মান দেখানো হয়।",
            "endpoint.drift": "ড্রিফট পাওয়া গেছে",
            "endpoint.incompleteShort": "অসম্পূর্ণ",
            "endpoint.incomplete": "তুলনা অসম্পূর্ণ",
            "endpoint.noDrift": "কোনো ড্রিফট নেই।",
            "endpoint.noComparisons": "এখনও কোনো তুলনা হয়নি।",
            "endpoint.compared": "তুলনা",
            "endpoint.withDrift": "ড্রিফটসহ",
            "endpoint.difference": "পার্থক্য",
            "endpoint.differences": "পার্থক্য",
            "endpoint.detailsUnavailable": "পার্থক্য শনাক্ত হয়েছে, কিন্তু সেগুলোর বিবরণ পাওয়া যাচ্ছে না।",
            "endpoint.rowsOmitted.one": "এই এন্ডপয়েন্টের আরও {n}টি পার্থক্যের সারি দেখানো হয়নি।",
            "endpoint.rowsOmitted.other": "এই এন্ডপয়েন্টের আরও {n}টি পার্থক্যের সারি দেখানো হয়নি।",
            "limit.title": "স্ন্যাপশটের কেবল একটি অংশ দেখানো হচ্ছে",
            "limit.endpoints": "{total}টি এন্ডপয়েন্টের মধ্যে {n}টি দেখানো হচ্ছে।",
            "limit.rows": "{total}টি পার্থক্যের সারির মধ্যে {n}টি দেখানো হচ্ছে।",
            "limit.json": "সব এন্ডপয়েন্টের সম্পূর্ণ তথ্য “JSON দেখুন” অংশে পাওয়া যাবে:",
            "endpoint.stoppedTitle": "তুলনা আগেই থেমে গেছে",
            "endpoint.stoppedBody": "তুলনার একটি সীমায় পৌঁছানো হয়েছে। আরও পার্থক্য থাকতে পারে।",
            "table.captionOn": "সর্বশেষ উদাহরণ · সময় UTC অনুযায়ী",
            "table.captionOff": "রেকর্ড করা পার্থক্য · সময় UTC অনুযায়ী",
            "col.path": "JSON পাথ",
            "col.kind": "পার্থক্য",
            "col.count": "সংখ্যা",
            "col.legacy": "লিগ্যাসি (primary)",
            "col.rewrite": "রিরাইট (shadow)",
            "col.first": "প্রথম দেখা",
            "col.last": "সর্বশেষ দেখা",
            "col.reason": "কারণ",
            "kind.value": "মান ভিন্ন",
            "kind.type": "টাইপ ভিন্ন",
            "kind.missing": "রিরাইটে নেই",
            "kind.extra": "শুধু রিরাইটে আছে",
            "kind.arrayLength": "অ্যারের দৈর্ঘ্য ভিন্ন",
            "kind.null": "এক পাশে null",
            "kind.truncated": "তুলনা অসম্পূর্ণ",
            "kind.other": "অন্য ধরনের পার্থক্য",
            "kind.httpStatus": "HTTP স্ট্যাটাস ভিন্ন",
            "budget.limit": "যে সীমায় পৌঁছেছে:",
            "budget.MaxDiffs": "পার্থক্যের সর্বোচ্চ সংখ্যায় পৌঁছানো হয়েছে।",
            "budget.MaxOutputBytes": "তুলনার আউটপুটের সর্বোচ্চ আকারে পৌঁছানো হয়েছে।",
            "budget.MaxTraversalSteps": "তুলনার সর্বোচ্চ কাজের সীমায় পৌঁছানো হয়েছে।",
            "budget.generic": "তুলনার সীমায় পৌঁছানো হয়েছে।",
            "budget.more": "আরও পার্থক্য থাকতে পারে।",
            "example.showFull": "পূর্ণ মান দেখুন",
            "empty.title": "এখনও কোনো তুলনা হয়নি।",
            "empty.body": "লিগ্যাসি API এবং তার রিরাইটের তুলনা করতে প্রক্সির মাধ্যমে একটি রিকোয়েস্ট পাঠান।",
            "empty.auto": "ফলাফল এখানে স্বয়ংক্রিয়ভাবে দেখা যাবে।",
            "empty.support": "ShadowDiff যোগ্য রিকোয়েস্টগুলো পটভূমিতে যাচাই করে।",
            "empty.failed": "তুলনার ফলাফল রেকর্ড হওয়ার আগেই শ্যাডো জব ব্যর্থ হয়েছে। রিরাইট সার্ভিস ও প্রক্সির লগ দেখুন।",
            "empty.refresh": "ড্যাশবোর্ড রিফ্রেশ করুন",
            "footer.descriptor": "সিনিয়র .NET ইঞ্জিনিয়ার",
            "footer.nav": "ফুটার",
            "footer.portfolio": "পোর্টফোলিও",
            "footer.repo": "ShadowDiff রিপোজিটরি",
            "footer.note": "ShadowDiff · পরিসংখ্যান মেমরিতে রাখা হয় এবং প্রক্সি রিস্টার্ট হলে মুছে যায়। সময় UTC অনুযায়ী।"
          };

          var store = {
            get: function (key) { try { return window.localStorage.getItem(key); } catch (e) { return null; } },
            set: function (key, value) { try { window.localStorage.setItem(key, value); } catch (e) { } }
          };

          // ---- Language ----------------------------------------------------------------------------
          var originalText = new WeakMap();
          var originalAria = new WeakMap();
          var lang = root.getAttribute("lang") === "bn" ? "bn" : "en";
          var select = document.getElementById("language");

          function has(dict, key) { return Object.prototype.hasOwnProperty.call(dict, key); }

          // Template placeholders and the attribute that supplies each value, e.g. {n} from data-count.
          var PLACEHOLDERS = { n: "data-count", total: "data-total" };

          function fill(template, el) {
            Object.keys(PLACEHOLDERS).forEach(function (name) {
              var value = el.getAttribute(PLACEHOLDERS[name]);
              if (value !== null) { template = template.split("{" + name + "}").join(value); }
            });
            return template;
          }

          function translateText(el) {
            var key = el.getAttribute("data-i18n");
            if (!originalText.has(el)) { originalText.set(el, el.textContent); }
            var text = lang === "bn" && has(BN, key) ? fill(BN[key], el) : originalText.get(el);
            if (el.textContent !== text) { el.textContent = text; }
          }

          function translateAria(el) {
            var key = el.getAttribute("data-i18n-aria");
            if (!originalAria.has(el)) { originalAria.set(el, el.getAttribute("aria-label") || ""); }
            var text = lang === "bn" && has(BN, key) ? fill(BN[key], el) : originalAria.get(el);
            if (el.getAttribute("aria-label") !== text) { el.setAttribute("aria-label", text); }
          }

          function applyLanguage(scope) {
            scope.querySelectorAll("[data-i18n]").forEach(translateText);
            scope.querySelectorAll("[data-i18n-aria]").forEach(translateAria);
          }

          // Points a script-managed element at a new key; English comes from EN.
          function setKey(el, key, aria) {
            el.setAttribute("data-i18n", key);
            originalText.set(el, fill(EN[key] || "", el));
            translateText(el);
            if (aria) {
              el.setAttribute("data-i18n-aria", key);
              originalAria.set(el, fill(EN[key] || "", el));
              translateAria(el);
            }
          }

          function setLanguage(value, persist) {
            lang = value === "bn" ? "bn" : "en";
            root.setAttribute("lang", lang);
            if (select && select.value !== lang) { select.value = lang; }
            if (persist) { store.set("ie.lang", lang); }
            applyLanguage(document);
          }

          if (select) {
            select.value = lang;
            select.addEventListener("change", function () { setLanguage(select.value, true); });
          }
          applyLanguage(document);
          root.classList.remove("i18n-pending");

          // ---- Theme -------------------------------------------------------------------------------
          var toggle = document.getElementById("theme-toggle");
          var systemDark = window.matchMedia ? window.matchMedia("(prefers-color-scheme: dark)") : null;
          var explicitTheme = (function () {
            var stored = store.get("ie.theme");
            return stored === "light" || stored === "dark" ? stored : null;
          })();
          var MOON = '<path d="M20.5 14.5A9 9 0 0 1 9.5 3.5A9 9 0 1 0 20.5 14.5Z"/>';
          var SUN = '<circle cx="12" cy="12" r="4"/><path d="M12 2V4M12 20V22M2 12H4M20 12H22M5 5L6.5 6.5M17.5 17.5L19 19M5 19L6.5 17.5M17.5 6.5L19 5"/>';

          function systemTheme() { return systemDark && systemDark.matches ? "dark" : "light"; }

          function applyTheme(theme) {
            root.setAttribute("data-theme", theme);
            document.querySelectorAll('meta[name="theme-color"]').forEach(function (meta) {
              meta.setAttribute("content", theme === "dark" ? "#111827" : "#ffffff");
            });
            if (!toggle) { return; }
            toggle.setAttribute("aria-pressed", String(theme === "dark"));
            var icon = toggle.querySelector("svg");
            if (icon) { icon.innerHTML = theme === "dark" ? SUN : MOON; }
          }

          applyTheme(explicitTheme || (root.getAttribute("data-theme") === "dark" ? "dark" : systemTheme()));

          if (toggle) {
            toggle.addEventListener("click", function () {
              explicitTheme = root.getAttribute("data-theme") === "dark" ? "light" : "dark";
              applyTheme(explicitTheme);
              store.set("ie.theme", explicitTheme);
            });
          }

          if (systemDark) {
            var onSystemChange = function () { if (!explicitTheme) { applyTheme(systemTheme()); } };
            if (systemDark.addEventListener) { systemDark.addEventListener("change", onSystemChange); }
            else if (systemDark.addListener) { systemDark.addListener(onSystemChange); }
          }

          window.addEventListener("storage", function (event) {
            if (event.key === null) {
              // localStorage.clear() in another tab: both preferences are gone, so fall back to the defaults.
              explicitTheme = null;
              applyTheme(systemTheme());
              setLanguage("en", false);
            } else if (event.key === "ie.theme") {
              explicitTheme = event.newValue === "light" || event.newValue === "dark" ? event.newValue : null;
              applyTheme(explicitTheme || systemTheme());
            } else if (event.key === "ie.lang") {
              setLanguage(event.newValue, false);
            }
          });

          // ---- Progressive refresh -----------------------------------------------------------------
          var seconds = Math.max(1, parseInt(main.getAttribute("data-refresh-seconds"), 10) || 5);
          var interval = seconds * 1000;
          var REGIONS = ["snapshot", "content"];
          var pauseButton = document.getElementById("refresh-toggle");
          var retryButton = document.getElementById("refresh-retry");
          var stateLabel = document.getElementById("refresh-label");
          var statusEl = document.getElementById("refresh-status");
          // pending is the token of the one request in flight; replacing or clearing it makes any
          // late response from that request stale, so it can never touch the page.
          // waiting is null or the reason ("selection" or "focus") a fetched snapshot is held in deferred.
          var paused = false, authBlocked = false, failures = 0, timer = null, pending = null, waiting = null, deferred = null;

          function announce(key, tone) {
            if (!statusEl) { return; }
            statusEl.setAttribute("data-tone", tone || "info");
            setKey(statusEl, key, false);
          }

          function schedule(delay) {
            if (timer !== null) { clearTimeout(timer); }
            timer = null;
            if (paused || authBlocked) { return; }
            timer = setTimeout(tick, delay);
          }

          function tick() {
            timer = null;
            if (paused || authBlocked || pending) { return; }
            if (document.hidden) { schedule(interval); return; }
            refresh(false);
          }

          function cancelPending() {
            var token = pending;
            pending = null;
            if (token && token.controller) { token.controller.abort(); }
          }

          // Hides the retry button without dropping keyboard focus on the floor.
          function hideRetry() {
            if (!retryButton || retryButton.hidden) { return; }
            if (document.activeElement === retryButton) {
              (pauseButton && !pauseButton.disabled ? pauseButton : main).focus();
            }
            retryButton.hidden = true;
          }

          function region(scope, name) { return scope.querySelector('[data-refresh="' + name + '"]'); }

          // A text selection inside a region would be lost by the swap, so the update waits for it.
          function isSelecting(regions) {
            var selection = window.getSelection ? window.getSelection() : null;
            if (!selection || selection.rangeCount === 0 || selection.isCollapsed) { return false; }
            return regions.some(function (el) { return selection.containsNode(el, true); });
          }

          // Focus inside a region (for example a clicked <summary>) does not block the update. It is
          // moved to the same control in the new snapshot: the summary of the details with the same
          // data-key, or the element with the same data-focus-key. Anything else falls back to main.
          function focusKey(regions) {
            var active = document.activeElement;
            if (!active || active === document.body) { return null; }
            if (!regions.some(function (el) { return el.contains(active); })) { return null; }
            if (active.hasAttribute("data-focus-key")) { return { attr: "data-focus-key", key: active.getAttribute("data-focus-key"), summary: false }; }
            var details = active.tagName === "SUMMARY" ? active.parentNode : null;
            if (details && details.tagName === "DETAILS" && details.hasAttribute("data-key")) {
              return { attr: "data-key", key: details.getAttribute("data-key"), summary: true };
            }
            return { attr: null };
          }

          // Whether the focused control has a counterpart in the incoming regions.
          function survives(target, nextRegions) {
            if (!target || !target.attr) { return true; }
            return nextRegions.some(function (el) {
              return Array.prototype.some.call(el.querySelectorAll("[" + target.attr + "]"), function (c) { return c.getAttribute(target.attr) === target.key; });
            });
          }

          function restoreFocus(target) {
            if (!target) { return; }
            var match = null;
            if (target.attr) {
              var candidates = main.querySelectorAll("[" + target.attr + "]");
              for (var i = 0; i < candidates.length && !match; i++) {
                if (candidates[i].getAttribute(target.attr) === target.key) { match = candidates[i]; }
              }
              if (match && target.summary) { match = match.querySelector("summary"); }
            }
            var el = match || main;
            try { el.focus({ preventScroll: true }); } catch (e) { el.focus(); }
          }

          function updateStateLabel() {
            if (!stateLabel) { return; }
            var key = authBlocked ? "refresh.stopped"
              : waiting === "selection" ? "refresh.waiting"
              : waiting === "focus" ? "refresh.waitingFocus"
              : paused ? "refresh.paused" : "refresh.auto";
            if (stateLabel.getAttribute("data-i18n") !== key) { setKey(stateLabel, key, false); }
          }

          function setWaiting(reason) {
            if (waiting === reason) { return; }
            waiting = reason;
            updateStateLabel();
          }

          function dropDeferred() {
            deferred = null;
            setWaiting(null);
          }

          // A held snapshot is applied as soon as the selection or focus that blocked it goes away,
          // without another request. Paused polling only keeps a snapshot fetched by "Retry now".
          function retryDeferred() {
            if (!deferred || pending || authBlocked) { return; }
            if (paused && !deferred.manual) { dropDeferred(); return; }
            var held = deferred;
            var result = apply(held.doc);
            if (result === "deferred") { return; }
            deferred = null;
            settle(result === "invalid" ? "error" : result);
          }

          document.addEventListener("selectionchange", retryDeferred);
          // focusout fires before the new element is focused, so the check runs once focus has settled.
          var onFocusMove = function () { if (deferred) { setTimeout(retryDeferred, 0); } };
          document.addEventListener("focusin", onFocusMove);
          document.addEventListener("focusout", onFocusMove);

          // Open disclosures by stable key, kept even while a row is briefly absent from a snapshot.
          var openKeys = new Set();
          main.addEventListener("toggle", function (event) {
            var d = event.target;
            if (!d || d.tagName !== "DETAILS" || !d.hasAttribute("data-key")) { return; }
            if (d.open) { openKeys.add(d.getAttribute("data-key")); } else { openKeys.delete(d.getAttribute("data-key")); }
          }, true);

          function keyed(parent, attr) {
            var out = [];
            if (!parent) { return out; }
            for (var i = 0; i < parent.children.length; i++) {
              if (parent.children[i].hasAttribute(attr)) { out.push(parent.children[i]); }
            }
            return out;
          }

          function byKey(elements, attr) {
            var map = new Map();
            elements.forEach(function (el) { map.set(el.getAttribute(attr), el); });
            return map;
          }

          // Reorders the keyed children of next so keys already on screen keep their current order and
          // new keys follow in server order. Truncation markers stay after the difference rows.
          function keepOrder(previous, next, attr) {
            var rank = new Map();
            keyed(previous, attr).forEach(function (el, i) { rank.set(el.getAttribute(attr), i); });
            var items = keyed(next, attr).map(function (el, i) {
              var known = rank.has(el.getAttribute(attr));
              return {
                el: el,
                group: el.classList.contains("row-truncated") ? 1 : 0,
                known: known ? 0 : 1,
                order: known ? rank.get(el.getAttribute(attr)) : i
              };
            });
            items.sort(function (a, b) { return a.group - b.group || a.known - b.known || a.order - b.order; });
            items.forEach(function (item) { next.appendChild(item.el); });
          }

          function reconcile(current, next) {
            var list = next.querySelector(".endpoint-list");
            if (!list) { return; }
            var oldList = current.querySelector(".endpoint-list");
            keepOrder(oldList, list, "data-endpoint-key");
            var oldArticles = byKey(keyed(oldList, "data-endpoint-key"), "data-endpoint-key");
            keyed(list, "data-endpoint-key").forEach(function (article) {
              var old = oldArticles.get(article.getAttribute("data-endpoint-key"));
              var body = article.querySelector("tbody");
              if (old && body) { keepOrder(old.querySelector("tbody"), body, "data-row-key"); }
            });
          }

          function visible(rect) { return rect.bottom > 0 && rect.top < window.innerHeight; }

          // The first visible difference row, or the endpoint card whose heading is on screen.
          function findAnchor() {
            var candidates = main.querySelectorAll("article[data-endpoint-key], tr[data-row-key]");
            var fallback = null;
            for (var i = 0; i < candidates.length; i++) {
              var el = candidates[i], rect = el.getBoundingClientRect();
              if (!visible(rect)) { continue; }
              var article = el.tagName === "ARTICLE" ? el : el.closest("article[data-endpoint-key]");
              if (!article) { continue; }
              var anchor = {
                endpoint: article.getAttribute("data-endpoint-key"),
                row: el === article ? null : el.getAttribute("data-row-key"),
                top: rect.top
              };
              if (el === article && rect.top < 0) { fallback = fallback || anchor; continue; }
              return anchor;
            }
            return fallback;
          }

          function restoreAnchor(anchor) {
            if (!anchor) { return; }
            var article = byKey(keyed(main.querySelector(".endpoint-list"), "data-endpoint-key"), "data-endpoint-key").get(anchor.endpoint);
            if (!article) { return; }
            var target = article;
            if (anchor.row !== null) {
              target = byKey(keyed(article.querySelector("tbody"), "data-row-key"), "data-row-key").get(anchor.row) || article;
              if (target === article) { return; }
            }
            var delta = target.getBoundingClientRect().top - anchor.top;
            if (delta !== 0) { window.scrollBy(0, delta); }
          }

          function apply(doc) {
            var pairs = [];
            for (var i = 0; i < REGIONS.length; i++) {
              var current = region(document, REGIONS[i]);
              var next = region(doc, REGIONS[i]);
              if (!current || !next) { return "invalid"; }
              pairs.push([current, next]);
            }
            var currentRegions = pairs.map(function (p) { return p[0]; });
            if (isSelecting(currentRegions)) { setWaiting("selection"); return "deferred"; }
            // A focused control that the new snapshot no longer has (for example the disclosure of an
            // example that became short) would drop keyboard focus, so the update waits for focus to move.
            var focusTarget = focusKey(currentRegions);
            if (!survives(focusTarget, pairs.map(function (p) { return p[1]; }))) { setWaiting("focus"); return "deferred"; }
            setWaiting(null);

            // Read open states from the DOM now: a queued toggle event may not have reached openKeys yet.
            main.querySelectorAll("details[data-key]").forEach(function (d) {
              if (d.open) { openKeys.add(d.getAttribute("data-key")); } else { openKeys.delete(d.getAttribute("data-key")); }
            });
            var anchor = findAnchor();
            pairs.forEach(function (pair) {
              var node = document.importNode(pair[1], true);
              node.querySelectorAll("script").forEach(function (s) { s.remove(); });
              reconcile(pair[0], node);
              pair[0].replaceWith(node);
            });
            main.querySelectorAll("details[data-key]").forEach(function (d) {
              if (openKeys.has(d.getAttribute("data-key"))) { d.open = true; }
            });
            applyLanguage(main);
            restoreAnchor(anchor);
            restoreFocus(focusTarget);
            return "ok";
          }

          function blockForAuth() {
            authBlocked = true;
            deferred = null;
            waiting = null;
            if (timer !== null) { clearTimeout(timer); timer = null; }
            hideRetry();
            if (pauseButton) {
              if (document.activeElement === pauseButton) { main.focus(); }
              pauseButton.disabled = true;
            }
            root.setAttribute("data-paused", "");
            updateStateLabel();
            announce("status.auth", "error");
          }

          function settle(outcome) {
            if (outcome === "ok") {
              if (failures > 0) { announce("status.recovered", "info"); }
              failures = 0;
              hideRetry();
              schedule(interval);
            } else if (outcome === "deferred") {
              schedule(interval);
            } else if (outcome === "auth") {
              blockForAuth();
            } else {
              failures++;
              // The snapshot on hold (if any) is superseded by the failure, and so is its waiting label.
              dropDeferred();
              if (retryButton) { retryButton.hidden = false; }
              announce("status.error", "error");
              schedule(Math.min(interval * Math.pow(2, failures - 1), 30000));
            }
          }

          // manual: started by "Retry now", which works even while automatic updates are paused.
          function refresh(manual) {
            if (pending || authBlocked) { return; }
            var token = { manual: manual, controller: window.AbortController ? new AbortController() : null };
            pending = token;
            function stale() { return pending !== token || (paused && !token.manual); }
            var timeout = token.controller ? setTimeout(function () { token.controller.abort(); }, 15000) : null;
            fetch("/shadowdiff", {
              credentials: "same-origin",
              cache: "no-store",
              headers: { Accept: "text/html" },
              signal: token.controller ? token.controller.signal : undefined
            }).then(function (response) {
              if (stale()) { return "stale"; }
              if (response.status === 401 || response.status === 403) { return "auth"; }
              if (!response.ok) { return "error"; }
              return response.text().then(function (text) {
                if (stale()) { return "stale"; }
                var doc = new DOMParser().parseFromString(text, "text/html");
                var result = apply(doc);
                if (result === "deferred") { deferred = { doc: doc, manual: token.manual }; } else { deferred = null; }
                return result === "invalid" ? "error" : result;
              });
            }).catch(function () {
              return "error";
            }).then(function (outcome) {
              if (timeout !== null) { clearTimeout(timeout); }
              if (pending !== token) { return; }
              pending = null;
              if (outcome === "stale") { schedule(interval); return; }
              settle(outcome);
            });
          }

          function setPaused(value) {
            if (authBlocked) { return; }
            paused = value;
            deferred = null;
            waiting = null;
            if (paused) { root.setAttribute("data-paused", ""); } else { root.removeAttribute("data-paused"); }
            if (pauseButton) { setKey(pauseButton, paused ? "refresh.resume" : "refresh.pause", true); }
            updateStateLabel();
            announce(paused ? "status.paused" : "status.resumed", "info");
            if (paused) { cancelPending(); }
            schedule(0);
          }

          if (pauseButton) {
            pauseButton.addEventListener("click", function () { setPaused(!paused); });
          }

          if (retryButton) {
            retryButton.addEventListener("click", function () {
              if (authBlocked) { return; }
              if (timer !== null) { clearTimeout(timer); timer = null; }
              // An automatic request may already be in flight (for example a backoff retry). Replace it
              // so the click always starts a fresh request instead of doing nothing.
              cancelPending();
              refresh(true);
            });
          }

          document.addEventListener("visibilitychange", function () {
            if (!document.hidden && !paused && !authBlocked && !pending && timer === null) { schedule(interval); }
          });

          schedule(interval);
        })();
        """;
}
