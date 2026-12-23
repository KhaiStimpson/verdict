import { useEffect, useRef } from 'react';
import type { ReducedMotionPreference, ThemePreference } from '../contracts.gen';
import { navigate, productName, useRoute } from '../router';
import { McpSection } from '../shell/McpPanel';
import { SymbolsSection } from '../shell/SymbolsPanel';
import { motionLabels, SAVE_FAILED, systemTheme, themeLabels, useSettings } from '../state/settings';

/**
 * Settings (Sagaro app standard §5): a full view, not a dialog. The theme is changed only here.
 * #/settings/mcp and #/settings/symbols open it at that section (the status bar items do).
 */
export function Settings() {
  const { arg } = useRoute();
  const theme = useSettings((s) => s.theme);
  const motion = useSettings((s) => s.reducedMotion);
  const saveFailed = useSettings((s) => s.saveFailed);
  const set = useSettings((s) => s.set);
  const heading = useRef<HTMLHeadingElement>(null);

  useEffect(() => {
    const target = arg ? document.getElementById(`settings-${arg}`) : null;
    if (target) target.scrollIntoView({ block: 'start' });
    (target?.querySelector<HTMLElement>('h3') ?? heading.current)?.focus({ preventScroll: !!target });
  }, [arg]);
  useEffect(() => () => useSettings.setState({ saveFailed: false }), []);

  return (
    <div className="view on settings scroll">
      <div className="settings-in">
        <h2 className="view-title" ref={heading} tabIndex={-1}>
          Settings
        </h2>

        <section className="settings-sec" aria-labelledby="settings-appearance-h" id="settings-appearance">
          <div className="g-pane-h">
            <h3 id="settings-appearance-h" tabIndex={-1}>
              Appearance
            </h3>
          </div>
          <div className="settings-body">
            <div className="settings-row">
              <div className="settings-label" id="theme-label">
                Theme
              </div>
              <div className="g-seg" role="group" aria-labelledby="theme-label">
                {(['system', 'light', 'dark'] as ThemePreference[]).map((t) => (
                  <button key={t} aria-pressed={theme === t} onClick={() => void set({ theme: t })}>
                    {themeLabels[t]}
                  </button>
                ))}
              </div>
              <span className="settings-hint">
                {theme === 'system' ? `Follows Windows, which is ${themeLabels[systemTheme()].toLowerCase()} now.` : ''}
              </span>
            </div>
            <div className="settings-row">
              <div className="settings-label" id="motion-label">
                Reduced motion
              </div>
              <div className="g-seg" role="group" aria-labelledby="motion-label">
                {(['system', 'on', 'off'] as ReducedMotionPreference[]).map((m) => (
                  <button key={m} aria-pressed={motion === m} onClick={() => void set({ reducedMotion: m })}>
                    {motionLabels[m]}
                  </button>
                ))}
              </div>
              <span className="settings-hint">
                {motion === 'system'
                  ? 'Follows the Windows animation effects setting.'
                  : motion === 'on'
                    ? 'Panels and menus appear without moving.'
                    : 'Panels and menus animate even if Windows turns animation off.'}
              </span>
            </div>
            {saveFailed && (
              <p className="mcp-state bad flush" role="alert">
                {SAVE_FAILED}
              </p>
            )}
          </div>
        </section>

        <section className="settings-sec" aria-labelledby="settings-mcp-h" id="settings-mcp">
          <div className="g-pane-h">
            <h3 id="settings-mcp-h" tabIndex={-1}>
              MCP server
            </h3>
          </div>
          <McpSection />
        </section>

        <section className="settings-sec" aria-labelledby="settings-symbols-h" id="settings-symbols">
          <div className="g-pane-h">
            <h3 id="settings-symbols-h" tabIndex={-1}>
              Symbols and source
            </h3>
          </div>
          <SymbolsSection />
        </section>

        <section className="settings-sec" aria-labelledby="settings-about-h" id="settings-about">
          <div className="g-pane-h">
            <h3 id="settings-about-h" tabIndex={-1}>
              About
            </h3>
          </div>
          <div className="settings-body">
            <button className="g-btn" onClick={() => navigate('about')}>
              About {productName}
            </button>
          </div>
        </section>
      </div>
    </div>
  );
}
