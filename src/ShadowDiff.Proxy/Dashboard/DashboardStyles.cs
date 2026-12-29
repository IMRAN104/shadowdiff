namespace ShadowDiff.Proxy.Dashboard;

/// <summary>
/// Static stylesheet for the dashboard: the shared Imran Emon brand tokens, header, footer and
/// components, plus the ShadowDiff-specific layout. Contains no interpolated values, so traffic can
/// never reach CSS.
/// </summary>
internal static class DashboardStyles
{
    /// <summary>The complete stylesheet, emitted inside a single <c>&lt;style&gt;</c> element.</summary>
    public const string Css = """
        :root,
        [data-theme="light"] {
          color-scheme: light;
          --bg: #f8fafc;
          --surface: #ffffff;
          --surface-subtle: #f1f5f9;
          --surface-hover: #e2e8f0;
          --text-primary: #0f172a;
          --text-secondary: #475569;
          --text-muted: #64748b;
          --border: #e2e8f0;
          --border-strong: #64748b;
          --accent: #0f5c5a;
          --accent-hover: #134e4a;
          --accent-active: #103f3c;
          --accent-subtle: #ccfbf1;
          --on-accent: #ffffff;
          --focus: #0f766e;
          --logo-bg: #0f5c5a;
          --logo-fg: #ffffff;
          --success: #166534;
          --success-bg: #f0fdf4;
          --warning: #92400e;
          --warning-bg: #fffbeb;
          --danger: #b91c1c;
          --danger-bg: #fef2f2;
          --info: #1e40af;
          --info-bg: #eff6ff;
          --shadow-none: none;
          --shadow-sm: 0 1px 2px rgb(15 23 42 / 0.05);
          --shadow-md: 0 4px 12px rgb(15 23 42 / 0.08);
          --shadow-lg: 0 12px 32px rgb(15 23 42 / 0.12);
        }

        [data-theme="dark"] {
          color-scheme: dark;
          --bg: #0b1220;
          --surface: #111827;
          --surface-subtle: #1e293b;
          --surface-hover: #334155;
          --text-primary: #f1f5f9;
          --text-secondary: #cbd5e1;
          --text-muted: #94a3b8;
          --border: #334155;
          --border-strong: #64748b;
          --accent: #5eead4;
          --accent-hover: #99f6e4;
          --accent-active: #2dd4bf;
          --accent-subtle: #134e4a;
          --on-accent: #0b1220;
          --focus: #5eead4;
          --logo-bg: #5eead4;
          --logo-fg: #0b1220;
          --success: #86efac;
          --success-bg: #052e16;
          --warning: #fcd34d;
          --warning-bg: #451a03;
          --danger: #fca5a5;
          --danger-bg: #450a0a;
          --info: #93c5fd;
          --info-bg: #172554;
          --shadow-sm: 0 1px 2px rgb(0 0 0 / 0.16);
          --shadow-md: 0 4px 12px rgb(0 0 0 / 0.24);
          --shadow-lg: 0 12px 32px rgb(0 0 0 / 0.32);
        }

        /* Without JavaScript no data-theme is set: follow the operating system. */
        @media (prefers-color-scheme: dark) {
          :root:not([data-theme]) {
            color-scheme: dark;
            --bg: #0b1220;
            --surface: #111827;
            --surface-subtle: #1e293b;
            --surface-hover: #334155;
            --text-primary: #f1f5f9;
            --text-secondary: #cbd5e1;
            --text-muted: #94a3b8;
            --border: #334155;
            --border-strong: #64748b;
            --accent: #5eead4;
            --accent-hover: #99f6e4;
            --accent-active: #2dd4bf;
            --accent-subtle: #134e4a;
            --on-accent: #0b1220;
            --focus: #5eead4;
            --logo-bg: #5eead4;
            --logo-fg: #0b1220;
            --success: #86efac;
            --success-bg: #052e16;
            --warning: #fcd34d;
            --warning-bg: #451a03;
            --danger: #fca5a5;
            --danger-bg: #450a0a;
            --info: #93c5fd;
            --info-bg: #172554;
            --shadow-sm: 0 1px 2px rgb(0 0 0 / 0.16);
            --shadow-md: 0 4px 12px rgb(0 0 0 / 0.24);
            --shadow-lg: 0 12px 32px rgb(0 0 0 / 0.32);
          }
        }

        :root {
          --font-sans: system-ui, -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, "Noto Sans Bengali", sans-serif;
          --font-bengali: "Noto Sans Bengali", "Nirmala UI", "Vrinda", system-ui, sans-serif;
          --font-mono: ui-monospace, "Cascadia Code", "SFMono-Regular", Consolas, "Liberation Mono", monospace;

          --text-xs: 0.8125rem;
          --text-sm: 0.875rem;
          --text-base: 1rem;
          --text-lg: 1.125rem;
          --text-xl: 1.5rem;
          --text-2xl: 1.875rem;
          --text-3xl: 2.5rem;

          --weight-regular: 400;
          --weight-medium: 500;
          --weight-semibold: 600;
          --weight-heading: 650;
          --weight-bold: 700;

          --space-0: 0;
          --space-1: 0.25rem;
          --space-2: 0.5rem;
          --space-3: 0.75rem;
          --space-4: 1rem;
          --space-5: 1.25rem;
          --space-6: 1.5rem;
          --space-8: 2rem;
          --space-10: 2.5rem;
          --space-12: 3rem;
          --space-16: 4rem;
          --space-20: 5rem;

          --container-max: 75rem;
          --reading-max: 45rem;
          --workspace-max: 90rem;
          --header-height: 4rem;

          --radius-xs: 4px;
          --radius-sm: 6px;
          --radius-md: 8px;
          --radius-lg: 12px;
          --radius-xl: 16px;
          --radius-full: 9999px;

          --duration-fast: 100ms;
          --duration-normal: 150ms;
          --duration-slow: 200ms;
          --ease-standard: cubic-bezier(0.2, 0, 0, 1);
        }

        *,
        *::before,
        *::after {
          box-sizing: border-box;
        }

        html {
          -webkit-text-size-adjust: 100%;
          text-size-adjust: 100%;
        }

        body {
          margin: 0;
          font-family: var(--font-sans);
          font-size: 1rem;
          line-height: 1.5;
          color: var(--text-primary);
          background: var(--bg);
          overflow-wrap: break-word;
        }

        :lang(bn) {
          font-family: var(--font-bengali);
          letter-spacing: normal;
          line-height: 1.7;
        }

        /* Bengali labels and metadata need at least 14px and a 1.6+ line height to stay legible; the
           13px English size and tighter line heights of these elements would otherwise apply. */
        html[lang="bn"] .badge,
        html[lang="bn"] .stat-sub,
        html[lang="bn"] .diff-table caption,
        html[lang="bn"] .diff-table th,
        html[lang="bn"] .cell-label,
        html[lang="bn"] .show-full {
          font-size: var(--text-sm);
          line-height: 1.7;
        }

        code,
        pre,
        kbd,
        samp,
        .mono,
        :lang(bn) code,
        :lang(bn) .mono {
          font-family: var(--font-mono);
        }

        h1, h2, h3, p, dl, dd, figure {
          margin: 0;
        }

        a {
          color: var(--accent);
          text-underline-offset: 3px;
        }

        a:hover {
          color: var(--accent-hover);
        }

        svg {
          flex-shrink: 0;
        }

        .numeric {
          font-variant-numeric: tabular-nums lining-nums;
        }

        .identifier {
          font-family: var(--font-mono);
          overflow-wrap: anywhere;
        }

        .container {
          width: 100%;
          max-width: var(--container-max);
          margin-inline: auto;
          padding-inline: var(--space-4);
        }

        @media (min-width: 40rem) {
          .container {
            padding-inline: var(--space-6);
          }
        }

        @media (min-width: 64rem) {
          .container {
            padding-inline: var(--space-8);
          }
        }

        /* Saved Bengali preference: hidden until the body script has translated the page. */
        html.i18n-pending body {
          visibility: hidden;
        }

        /* Accessibility foundations */
        :focus-visible {
          outline: 3px solid var(--focus);
          outline-offset: 3px;
        }

        .sr-only,
        .skip-link:not(:focus) {
          position: absolute;
          width: 1px;
          height: 1px;
          padding: 0;
          margin: -1px;
          overflow: hidden;
          clip-path: inset(50%);
          white-space: nowrap;
          border: 0;
        }

        .skip-link:focus {
          position: fixed;
          inset-block-start: var(--space-3);
          inset-inline-start: var(--space-3);
          z-index: 1000;
          padding: var(--space-3) var(--space-4);
          border-radius: var(--radius-md);
          background: var(--accent);
          color: var(--on-accent);
        }

        [hidden],
        html:not(.js) .js-only {
          display: none !important;
        }

        /* Header */
        .site-header {
          background: var(--surface);
          border-bottom: 1px solid var(--border);
        }

        .header-inner,
        .brand-lockup,
        .brand,
        .primary-nav,
        .header-actions {
          display: flex;
          align-items: center;
        }

        .header-inner {
          min-height: var(--header-height);
          gap: var(--space-6);
          flex-wrap: wrap;
        }

        .brand-lockup {
          gap: var(--space-4);
          min-width: 0;
        }

        .brand,
        .product-name,
        .primary-nav a {
          color: var(--text-primary);
          text-decoration: none;
        }

        .brand {
          gap: 10px;
          min-height: 44px;
        }

        .brand-name {
          font-size: var(--text-base);
          font-weight: var(--weight-heading);
          letter-spacing: -0.025em;
          white-space: nowrap;
        }

        .brand-divider {
          width: 1px;
          height: 20px;
          background: var(--border);
        }

        .product-name {
          display: inline-flex;
          align-items: center;
          min-height: 44px;
          font-size: var(--text-base);
          font-weight: var(--weight-semibold);
          letter-spacing: -0.015em;
        }

        .primary-nav {
          margin-inline-start: auto;
          gap: var(--space-5);
          flex-wrap: wrap;
        }

        .primary-nav a {
          display: inline-flex;
          align-items: center;
          min-height: 44px;
          padding-block: var(--space-2);
          border-bottom: 2px solid transparent;
          font-size: var(--text-sm);
          font-weight: var(--weight-medium);
          color: var(--text-secondary);
        }

        .primary-nav a:hover,
        .primary-nav a[aria-current="page"] {
          color: var(--accent);
        }

        .primary-nav a[aria-current="page"] {
          border-bottom-color: var(--accent);
        }

        .header-actions {
          gap: var(--space-1);
        }

        .icon-button,
        .language-select {
          min-width: 44px;
          min-height: 44px;
          border: 1px solid transparent;
          border-radius: var(--radius-md);
          background: transparent;
          color: var(--text-secondary);
          font: inherit;
          font-size: var(--text-sm);
          cursor: pointer;
        }

        .icon-button {
          display: inline-grid;
          place-items: center;
        }

        .language-select {
          padding-inline: var(--space-2);
          border-color: var(--border-strong);
          background: var(--surface);
        }

        .icon-button:hover,
        .language-select:hover {
          background: var(--surface-subtle);
          color: var(--text-primary);
        }

        .icon-button[aria-pressed="true"] {
          color: var(--accent);
          background: var(--accent-subtle);
          border-color: var(--accent);
        }

        @media (max-width: 47.99rem) {
          .header-inner {
            min-height: 56px;
            gap: var(--space-2);
          }

          .brand-name,
          .brand-divider {
            display: none;
          }

          .brand-lockup {
            gap: var(--space-2);
          }

          .brand {
            min-width: 44px;
            justify-content: center;
          }

          .brand svg {
            width: 24px;
            height: 24px;
          }

          .header-actions {
            margin-inline-start: auto;
          }

          /* Only two real routes: wrap them onto their own row instead of hiding them in a menu. */
          .primary-nav {
            order: 3;
            width: 100%;
            margin: 0;
            gap: var(--space-4);
          }
        }

        /* Footer */
        .site-footer {
          margin-top: var(--space-16);
          border-top: 1px solid var(--border);
          background: var(--surface);
          color: var(--text-secondary);
        }

        .footer-inner {
          padding-block: var(--space-8);
        }

        .footer-top,
        .footer-bottom,
        .footer-brand,
        .footer-links {
          display: flex;
          align-items: center;
        }

        .footer-top,
        .footer-bottom {
          justify-content: space-between;
          gap: var(--space-4);
          flex-wrap: wrap;
        }

        .footer-brand {
          gap: var(--space-3);
          text-decoration: none;
          color: var(--text-primary);
        }

        .footer-identity {
          display: grid;
          gap: var(--space-1);
        }

        .footer-identity strong {
          font-size: var(--text-base);
          font-weight: var(--weight-semibold);
          letter-spacing: -0.015em;
        }

        .footer-identity > span {
          color: var(--text-secondary);
          font-size: var(--text-sm);
        }

        .footer-links {
          gap: var(--space-5);
          flex-wrap: wrap;
        }

        .footer-links a {
          display: inline-flex;
          align-items: center;
          min-height: 44px;
          color: var(--text-secondary);
          font-size: var(--text-sm);
          text-decoration: none;
        }

        .footer-links a:hover {
          color: var(--accent);
          text-decoration: underline;
          text-underline-offset: 3px;
        }

        .footer-note {
          margin-top: var(--space-4);
          color: var(--text-secondary);
          font-size: var(--text-sm);
          line-height: 1.6;
        }

        .footer-bottom {
          margin-top: var(--space-6);
          padding-top: var(--space-4);
          border-top: 1px solid var(--border);
          color: var(--text-muted);
        }

        .footer-bottom small {
          font-size: var(--text-xs);
        }

        @media (max-width: 39.99rem) {
          .footer-top {
            flex-direction: column;
            align-items: flex-start;
          }

          .footer-links {
            gap: var(--space-4);
          }
        }

        /* Buttons */
        .btn {
          display: inline-flex;
          align-items: center;
          justify-content: center;
          gap: var(--space-2);
          min-height: 44px;
          padding: 10px var(--space-4);
          border: 1px solid transparent;
          border-radius: var(--radius-md);
          font-family: inherit;
          font-size: var(--text-sm);
          font-weight: var(--weight-semibold);
          line-height: 1.5;
          text-align: center;
          text-decoration: none;
          cursor: pointer;
          transition: background-color 150ms ease, border-color 150ms ease, color 150ms ease;
        }

        .btn-secondary {
          background: var(--surface);
          color: var(--text-primary);
          border-color: var(--border-strong);
        }

        .btn-secondary:hover:not(:disabled) {
          background: var(--surface-subtle);
          color: var(--text-primary);
        }

        .btn-ghost {
          background: transparent;
          color: var(--accent);
        }

        .btn-ghost:hover:not(:disabled) {
          background: var(--accent-subtle);
        }

        .btn:disabled {
          background: var(--surface-subtle);
          border-color: var(--border);
          color: var(--text-secondary);
          cursor: not-allowed;
        }

        /* Cards */
        .card {
          display: grid;
          min-width: 0;
          gap: var(--space-4);
          padding: var(--space-6);
          background: var(--surface);
          border: 1px solid var(--border);
          border-radius: var(--radius-lg);
        }

        .card-header {
          display: flex;
          align-items: flex-start;
          justify-content: space-between;
          flex-wrap: wrap;
          gap: var(--space-3);
        }

        .card-title {
          margin: 0;
          color: var(--text-primary);
          font-size: var(--text-lg);
          font-weight: var(--weight-semibold);
          line-height: 1.45;
          letter-spacing: -0.01em;
        }

        .card-description {
          margin: 0;
          color: var(--text-secondary);
          font-size: var(--text-sm);
          line-height: 1.6;
        }

        @media (max-width: 39.99rem) {
          .card {
            padding: var(--space-4);
          }
        }

        /* Badges */
        .badge {
          display: inline-flex;
          align-items: center;
          gap: 6px;
          width: fit-content;
          max-width: 100%;
          padding: 4px 10px;
          border-radius: var(--radius-full);
          font-size: var(--text-xs);
          font-weight: var(--weight-medium);
          line-height: 1.5;
          overflow-wrap: anywhere;
        }

        .badge svg {
          width: 14px;
          height: 14px;
        }

        .badge-success { color: var(--success); background: var(--success-bg); }
        .badge-warning { color: var(--warning); background: var(--warning-bg); }
        .badge-danger { color: var(--danger); background: var(--danger-bg); }
        .badge-info { color: var(--info); background: var(--info-bg); }
        .badge-accent { color: var(--accent); background: var(--accent-subtle); }
        .badge-neutral { color: var(--text-secondary); background: var(--surface-subtle); }

        /* Page layout */
        main {
          display: grid;
          gap: var(--space-8);
          padding-block: var(--space-8) 0;
        }

        main:focus {
          outline: none;
        }

        .refresh-region {
          display: grid;
          gap: var(--space-8);
          min-width: 0;
        }

        .overview {
          display: flex;
          flex-wrap: wrap;
          align-items: flex-start;
          justify-content: space-between;
          gap: var(--space-4) var(--space-8);
        }

        .overview-text {
          display: grid;
          gap: var(--space-3);
          max-width: var(--reading-max);
          min-width: 0;
        }

        .page-title {
          font-size: var(--text-2xl);
          line-height: 38px;
          font-weight: var(--weight-bold);
          letter-spacing: -0.025em;
        }

        .intro {
          color: var(--text-secondary);
          max-width: 72ch;
        }

        .overview-meta {
          display: grid;
          gap: var(--space-2);
          justify-items: end;
          text-align: end;
          min-width: 0;
        }

        .snapshot {
          display: grid;
          color: var(--text-secondary);
          font-size: var(--text-sm);
        }

        .snapshot time {
          color: var(--text-primary);
          font-weight: var(--weight-medium);
        }

        .refresh-controls {
          display: flex;
          flex-wrap: wrap;
          align-items: center;
          justify-content: flex-end;
          gap: var(--space-2) var(--space-3);
        }

        .refresh-state {
          display: inline-flex;
          align-items: center;
          gap: var(--space-2);
          color: var(--text-secondary);
          font-size: var(--text-sm);
        }

        .refresh-dot {
          width: 8px;
          height: 8px;
          border-radius: var(--radius-full);
          background: var(--success);
        }

        html[data-paused] .refresh-dot {
          background: var(--text-muted);
        }

        .refresh-status {
          flex-basis: 100%;
          color: var(--text-secondary);
          font-size: var(--text-sm);
        }

        /* Collapsed but still in the accessibility tree, so the first announcement is not missed. */
        .refresh-status:empty {
          position: absolute;
          width: 1px;
          height: 1px;
          overflow: hidden;
          clip-path: inset(50%);
        }

        .refresh-status[data-tone="error"] {
          color: var(--danger);
        }

        .noscript-note {
          flex-basis: 100%;
          font-size: var(--text-sm);
          color: var(--text-secondary);
        }

        .noscript-note a {
          display: inline-flex;
          align-items: center;
          min-height: 44px;
          font-weight: var(--weight-semibold);
        }

        @media (max-width: 47.99rem) {
          .overview-meta {
            justify-items: start;
            text-align: start;
          }

          .refresh-controls {
            justify-content: flex-start;
          }

          .page-title {
            font-size: 1.625rem;
            line-height: 34px;
          }
        }

        /* Summary cards */
        .summary-grid {
          display: grid;
          grid-template-columns: repeat(4, minmax(0, 1fr));
          gap: var(--space-4);
        }

        .stat {
          gap: var(--space-2);
          align-content: start;
        }

        .stat dt {
          display: flex;
          align-items: center;
          gap: var(--space-2);
          color: var(--text-secondary);
          font-size: var(--text-sm);
          font-weight: var(--weight-semibold);
        }

        .stat dt svg {
          width: 18px;
          height: 18px;
          color: var(--accent);
        }

        .stat-value {
          font-size: 2rem;
          line-height: 40px;
          font-weight: var(--weight-bold);
          letter-spacing: -0.025em;
          overflow-wrap: anywhere;
        }

        .stat-denominator {
          color: var(--text-secondary);
          font-size: var(--text-xl);
          font-weight: var(--weight-semibold);
        }

        .stat-sub {
          color: var(--text-secondary);
          font-size: var(--text-xs);
        }

        .tone-warning { color: var(--warning); }
        .tone-danger { color: var(--danger); }

        @media (max-width: 63.99rem) {
          .summary-grid {
            grid-template-columns: repeat(2, minmax(0, 1fr));
          }
        }

        @media (max-width: 39.99rem) {
          .summary-grid {
            gap: var(--space-3);
          }

          .stat-value {
            font-size: 1.625rem;
            line-height: 34px;
          }

          .stat-denominator {
            font-size: var(--text-lg);
          }
        }

        @media (max-width: 22.49rem) {
          .summary-grid {
            grid-template-columns: minmax(0, 1fr);
          }
        }

        /* Pipeline health */
        .pipeline-head {
          display: flex;
          flex-wrap: wrap;
          align-items: flex-start;
          justify-content: space-between;
          gap: var(--space-4);
        }

        .pipeline-head > div:first-child {
          display: grid;
          gap: var(--space-1);
          min-width: 0;
        }

        .section-title {
          font-size: var(--text-xl);
          line-height: 32px;
          font-weight: var(--weight-heading);
          letter-spacing: -0.02em;
        }

        .queue {
          display: grid;
          gap: var(--space-2);
          width: min(100%, 20rem);
        }

        .queue-row {
          display: flex;
          justify-content: space-between;
          align-items: baseline;
          gap: var(--space-3);
          font-size: var(--text-sm);
        }

        .queue-row label,
        .queue-label {
          font-weight: var(--weight-semibold);
        }

        .queue-meter {
          display: block;
          width: 100%;
          height: 10px;
          border: 1px solid var(--border-strong);
          border-radius: var(--radius-full);
          background: var(--surface-subtle);
          overflow: hidden;
          appearance: none;
          -webkit-appearance: none;
        }

        .queue-meter::-webkit-meter-bar {
          height: 8px;
          border: 0;
          border-radius: var(--radius-full);
          background: var(--surface-subtle);
        }

        .queue-meter::-webkit-meter-optimum-value,
        .queue-meter::-webkit-meter-suboptimum-value,
        .queue-meter::-webkit-meter-even-less-good-value {
          border-radius: var(--radius-full);
          background: var(--accent);
        }

        .queue-meter::-moz-meter-bar {
          border-radius: var(--radius-full);
          background: var(--accent);
        }

        .queue-warning .queue-meter::-webkit-meter-optimum-value,
        .queue-warning .queue-meter::-webkit-meter-suboptimum-value,
        .queue-warning .queue-meter::-webkit-meter-even-less-good-value { background: var(--warning); }
        .queue-warning .queue-meter::-moz-meter-bar { background: var(--warning); }
        .queue-full .queue-meter::-webkit-meter-optimum-value,
        .queue-full .queue-meter::-webkit-meter-suboptimum-value,
        .queue-full .queue-meter::-webkit-meter-even-less-good-value { background: var(--danger); }
        .queue-full .queue-meter::-moz-meter-bar { background: var(--danger); }

        .queue-note {
          font-size: var(--text-sm);
          font-weight: var(--weight-semibold);
        }

        .queue-warning .queue-note { color: var(--warning); }
        .queue-full .queue-note { color: var(--danger); }

        .pipeline-groups {
          display: grid;
          grid-template-columns: repeat(3, minmax(0, 1fr));
          border-top: 1px solid var(--border);
          padding-top: var(--space-4);
        }

        .pipeline-group {
          display: grid;
          gap: var(--space-3);
          align-content: start;
          padding-inline: var(--space-5);
          min-width: 0;
        }

        .pipeline-group:first-child {
          padding-inline-start: 0;
        }

        .pipeline-group:last-child {
          padding-inline-end: 0;
        }

        .pipeline-group + .pipeline-group {
          border-inline-start: 1px solid var(--border);
        }

        .group-title {
          font-size: var(--text-sm);
          font-weight: var(--weight-semibold);
        }

        .metric-list {
          display: grid;
          gap: var(--space-3);
        }

        .metric {
          display: flex;
          justify-content: space-between;
          align-items: baseline;
          gap: var(--space-3);
          font-size: var(--text-sm);
        }

        .metric dt {
          color: var(--text-secondary);
          min-width: 0;
        }

        .metric dd {
          font-size: 0.9375rem;
          font-weight: var(--weight-semibold);
          text-align: end;
        }

        .pipeline-help summary {
          display: inline-flex;
          align-items: center;
          gap: var(--space-2);
          min-height: 44px;
          list-style: none;
          color: var(--accent);
          font-size: var(--text-sm);
          font-weight: var(--weight-semibold);
          cursor: pointer;
        }

        .pipeline-help summary::-webkit-details-marker {
          display: none;
        }

        /* inline-flex drops the native marker, so draw a disclosure triangle that turns when open. */
        .pipeline-help summary::before {
          content: "";
          flex: none;
          width: 0;
          height: 0;
          border-style: solid;
          border-width: 5px 0 5px 7px;
          border-color: transparent transparent transparent currentColor;
          transition: transform 150ms ease;
        }

        .pipeline-help[open] summary::before {
          transform: rotate(90deg);
        }

        .pipeline-help[open] summary {
          margin-bottom: var(--space-2);
        }

        .pipeline-help p {
          max-width: var(--reading-max);
          color: var(--text-secondary);
          font-size: var(--text-sm);
          line-height: 1.6;
        }

        .pipeline-help p + p {
          margin-top: var(--space-2);
        }

        @media (max-width: 47.99rem) {
          .queue {
            width: 100%;
          }
        }

        @media (max-width: 39.99rem) {
          .pipeline-groups {
            grid-template-columns: minmax(0, 1fr);
            padding-top: 0;
          }

          .pipeline-group,
          .pipeline-group:first-child,
          .pipeline-group:last-child {
            padding: var(--space-4) 0;
          }

          .pipeline-group + .pipeline-group {
            border-inline-start: 0;
            border-top: 1px solid var(--border);
          }
        }

        /* Banners */
        .banner {
          display: flex;
          align-items: flex-start;
          gap: var(--space-3);
          padding: var(--space-4) var(--space-5);
          border: 1px solid currentColor;
          border-radius: var(--radius-lg);
          font-size: var(--text-sm);
        }

        .banner svg {
          width: 20px;
          height: 20px;
          margin-top: 1px;
        }

        .banner-body {
          display: grid;
          gap: var(--space-1);
          min-width: 0;
          color: var(--text-primary);
        }

        .banner-title {
          font-weight: var(--weight-semibold);
        }

        .banner-warning { color: var(--warning); background: var(--warning-bg); }
        .banner-success { color: var(--success); background: var(--success-bg); }

        .banner-warning .banner-title { color: var(--warning); }
        .banner-success .banner-title { color: var(--success); }

        /* Endpoints */
        .endpoints {
          display: grid;
          gap: var(--space-4);
        }

        .endpoints-head {
          display: flex;
          flex-wrap: wrap;
          justify-content: space-between;
          align-items: flex-start;
          gap: var(--space-3) var(--space-8);
        }

        .endpoints-head > div:first-child {
          display: grid;
          gap: var(--space-1);
          min-width: 0;
        }

        .endpoints-head .section-title {
          display: flex;
          align-items: center;
          gap: var(--space-3);
        }

        .examples-indicator {
          display: flex;
          align-items: flex-start;
          gap: var(--space-2);
          max-width: 24rem;
          font-size: var(--text-sm);
          color: var(--text-secondary);
        }

        .examples-indicator svg {
          width: 18px;
          height: 18px;
          margin-top: 2px;
          color: var(--accent);
        }

        .examples-indicator strong {
          display: block;
          color: var(--text-primary);
          font-weight: var(--weight-semibold);
        }

        .endpoint-list {
          display: grid;
          gap: var(--space-4);
        }

        .endpoint {
          gap: var(--space-4);
        }

        .endpoint-head {
          display: flex;
          flex-wrap: wrap;
          justify-content: space-between;
          align-items: flex-start;
          gap: var(--space-2) var(--space-4);
        }

        .endpoint-title {
          display: flex;
          flex-wrap: wrap;
          align-items: baseline;
          gap: var(--space-2) var(--space-3);
          min-width: 0;
          font-size: var(--text-base);
          line-height: 24px;
          font-weight: var(--weight-semibold);
        }

        .method {
          padding: 2px 8px;
          border-radius: var(--radius-xs);
          background: var(--accent-subtle);
          color: var(--accent);
          font-family: var(--font-mono);
          font-size: var(--text-xs);
          font-weight: var(--weight-semibold);
        }

        .endpoint-path {
          min-width: 0;
          font-family: var(--font-mono);
          /* Keep every space visible: paths that differ only in whitespace must not look identical. */
          white-space: break-spaces;
          overflow-wrap: anywhere;
          word-break: break-word;
        }

        .endpoint-status {
          display: flex;
          flex-wrap: wrap;
          gap: var(--space-2);
        }

        .endpoint-counts {
          display: flex;
          flex-wrap: wrap;
          gap: var(--space-1) var(--space-6);
          color: var(--text-secondary);
          font-size: var(--text-sm);
        }

        .endpoint-note {
          color: var(--text-secondary);
          font-size: var(--text-sm);
        }

        .incomplete-note {
          display: grid;
          gap: var(--space-1);
          padding: var(--space-3) var(--space-4);
          border-radius: var(--radius-md);
          background: var(--warning-bg);
          color: var(--text-primary);
          font-size: var(--text-sm);
        }

        .incomplete-note strong {
          color: var(--warning);
        }

        /* Shown when the page renders only part of a very large snapshot. */
        .limit-note {
          display: grid;
          gap: var(--space-1);
          padding: var(--space-3) var(--space-4);
          border: 1px solid var(--border);
          border-radius: var(--radius-md);
          background: var(--surface-subtle);
          color: var(--text-primary);
          font-size: var(--text-sm);
        }

        .limit-note-title {
          font-weight: var(--weight-semibold);
        }

        .limit-note code {
          font-family: var(--font-mono);
          overflow-wrap: anywhere;
        }

        /* Difference table */
        /* The overflow box clips; 6px of padding (cancelled by the margin) keeps room for the
           3px focus outline plus its 3px offset on edge-aligned controls. */
        .table-wrap {
          overflow-x: auto;
          -webkit-overflow-scrolling: touch;
          max-width: calc(100% + 12px);
          margin: -6px;
          padding: 6px;
        }

        .diff-table {
          width: 100%;
          border-collapse: collapse;
          table-layout: fixed;
          font-size: var(--text-sm);
          line-height: 22px;
        }

        .diff-table caption {
          padding-bottom: var(--space-2);
          color: var(--text-secondary);
          font-size: var(--text-xs);
          text-align: start;
        }

        .diff-table th {
          padding: var(--space-2) var(--space-4);
          background: var(--surface-subtle);
          color: var(--text-secondary);
          font-size: var(--text-xs);
          font-weight: var(--weight-semibold);
          text-align: start;
          vertical-align: bottom;
        }

        .diff-table td {
          padding: 14px var(--space-4);
          border-top: 1px solid var(--border);
          vertical-align: top;
          min-width: 0;
          overflow-wrap: anywhere;
        }

        .diff-table tbody tr:hover {
          background: var(--surface-subtle);
        }

        /* Example chips share the hover background, so lift them to the card surface on hover. */
        .diff-table tbody tr:hover .example {
          background: var(--surface);
          box-shadow: inset 0 0 0 1px var(--border);
        }

        .diff-table .col-path { width: 18%; }
        .diff-table .col-kind { width: 20%; }
        .diff-table .col-count { width: 7%; }
        .diff-table .col-example { width: 14%; }
        .diff-table .col-time { width: 13.5%; }

        .diff-table .num {
          text-align: end;
        }

        .cell-label {
          display: none;
        }

        .kind {
          display: grid;
          gap: var(--space-1);
          justify-items: start;
        }

        .kind-enum {
          color: var(--text-secondary);
          font-family: var(--font-mono);
          font-size: var(--text-xs);
          overflow-wrap: anywhere;
        }

        .path {
          font-family: var(--font-mono);
          font-size: 0.8125rem;
          white-space: break-spaces;
          overflow-wrap: anywhere;
        }

        .example {
          display: inline-block;
          max-width: 100%;
          padding: 1px 6px;
          border-radius: var(--radius-xs);
          background: var(--surface-subtle);
          color: var(--text-primary);
          font-size: 0.8125rem;
          line-height: 20px;
          white-space: pre-wrap;
          overflow-wrap: anywhere;
          word-break: normal;
        }

        .example-missing {
          color: var(--text-secondary);
          font-style: italic;
        }

        .example-long summary {
          display: grid;
          gap: var(--space-1);
          cursor: pointer;
          list-style: none;
        }

        .example-long summary::-webkit-details-marker {
          display: none;
        }

        .show-full {
          display: inline-flex;
          align-items: center;
          min-height: 44px;
          color: var(--accent);
          font-size: var(--text-xs);
          font-weight: var(--weight-semibold);
          text-decoration: underline;
          text-underline-offset: 3px;
        }

        .example-long[open] .example-preview {
          display: none;
        }

        .diff-table time {
          color: var(--text-secondary);
          font-size: var(--text-xs);
        }

        .row-truncated td {
          background: var(--warning-bg);
        }

        .row-truncated:hover td {
          background: var(--warning-bg);
        }

        .truncation-reason {
          display: grid;
          gap: var(--space-1);
          color: var(--text-primary);
        }

        .truncation-reason code {
          color: var(--warning);
          font-weight: var(--weight-semibold);
          overflow-wrap: anywhere;
        }

        /* Compact: the same table markup laid out as structured records. */
        @media (max-width: 63.99rem) {
          .diff-table,
          .diff-table tbody {
            display: block;
            width: 100%;
          }

          .diff-table caption {
            display: block;
          }

          .diff-table colgroup {
            display: none;
          }

          .diff-table thead {
            position: absolute;
            width: 1px;
            height: 1px;
            padding: 0;
            margin: -1px;
            overflow: hidden;
            clip-path: inset(50%);
            white-space: nowrap;
            border: 0;
          }

          .diff-table tr {
            display: grid;
            grid-template-columns: minmax(0, 1fr) minmax(0, 1fr);
            gap: var(--space-3) var(--space-4);
            padding: var(--space-4) 0;
            border-top: 1px solid var(--border);
          }

          .diff-table tbody tr:hover {
            background: transparent;
          }

          .diff-table tbody tr:hover .example {
            background: var(--surface-subtle);
            box-shadow: none;
          }

          .diff-table td,
          .row-truncated td {
            display: block;
            padding: 0;
            border: 0;
            background: transparent;
          }

          .row-truncated {
            padding-inline: var(--space-3);
            border-radius: var(--radius-md);
            background: var(--warning-bg);
          }

          .row-truncated:hover {
            background: var(--warning-bg);
          }

          .diff-table .num {
            text-align: end;
          }

          .cell-label {
            display: block;
            margin-bottom: var(--space-1);
            color: var(--text-secondary);
            font-size: var(--text-xs);
            font-weight: var(--weight-semibold);
          }

          /* Path and count share the first line; kind and reason span the record. */
          .cell-path { order: 1; }
          .cell-count { order: 2; }
          .cell-kind { order: 3; }
          .cell-legacy,
          .cell-reason { order: 4; }
          .cell-rewrite { order: 5; }
          .cell-first { order: 6; }
          .cell-last { order: 7; }

          .cell-kind,
          .cell-reason {
            grid-column: 1 / -1;
          }
        }

        @media (max-width: 39.99rem) {
          .diff-table tr {
            grid-template-columns: minmax(0, 1fr);
          }

          .diff-table td {
            grid-column: 1 / -1;
          }

          .diff-table .num {
            text-align: start;
          }

          .endpoint-status {
            flex-basis: 100%;
          }
        }

        /* Empty state */
        .empty-state {
          justify-items: start;
          gap: var(--space-3);
        }

        .empty-state svg {
          width: 40px;
          height: 40px;
          color: var(--accent);
        }

        .empty-state p {
          max-width: var(--reading-max);
          color: var(--text-secondary);
        }

        .empty-state .empty-title {
          color: var(--text-primary);
          font-size: var(--text-lg);
          font-weight: var(--weight-semibold);
        }

        html.js:not([data-paused]) .manual-refresh,
        html:not(.js) .auto-claim,
        html[data-paused] .auto-claim {
          display: none;
        }

        .manual-refresh a {
          display: inline-flex;
          align-items: center;
          min-height: 44px;
          font-weight: var(--weight-semibold);
        }

        @media (forced-colors: active) {
          :focus-visible {
            outline: 3px solid Highlight;
          }

          .btn,
          .input,
          .icon-button,
          .language-select,
          .badge,
          .method,
          .queue-meter,
          .banner {
            border: 1px solid ButtonText;
          }

          .refresh-dot {
            background: CanvasText;
          }
        }

        @media (prefers-reduced-motion: reduce) {
          *,
          *::before,
          *::after {
            animation-duration: 0.01ms !important;
            animation-iteration-count: 1 !important;
            transition-duration: 0.01ms !important;
            scroll-behavior: auto !important;
          }
        }
        """;
}
