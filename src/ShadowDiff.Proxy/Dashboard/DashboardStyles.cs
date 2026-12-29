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

