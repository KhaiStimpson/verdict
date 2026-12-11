import { useState } from 'react';
import { rpc } from '../rpc/client';
import { productLine, productName } from '../router';
import { useRpc } from '../state/queries';

const links = [
  { label: 'Source on GitHub', url: 'https://github.com/KhaiStimpson/dump-debugger' },
  { label: 'sagaro.stimpson.dev/verdict', url: 'https://sagaro.stimpson.dev/verdict' },
];

/** The facts "Copy version info" puts on the clipboard, one per line, for a bug report. */
export function versionInfo(info: {
  version: string;
  commit: string | null;
  os: string | null;
  runtime: string | null;
  webView: string | null;
  hostArchitecture: string;
}): string {
  return [
    `${productName} ${info.version}${info.commit ? ` (${info.commit})` : ''}`,
    info.os,
    info.runtime,
    info.webView ? `WebView2 ${info.webView}` : null,
    `Architecture ${info.hostArchitecture}`,
  ]
    .filter(Boolean)
    .join('\n');
}

/**
 * About (Sagaro app standard §5): the Sagaro lockup, the product icon and name, the version and
 * commit, the one-line description, the links, and "Copy version info". The repo has no LICENSE
 * file, so there is no licence link.
 */
export function About() {
  const info = useRpc('app.info', {});
  const [copied, setCopied] = useState(false);

  const copy = () => {
    if (!info.data) return;
    void navigator.clipboard?.writeText(versionInfo(info.data));
    setCopied(true);
    window.setTimeout(() => setCopied(false), 1500);
  };

  return (
    <div className="view on about scroll">
      <div className="about-in">
        <img className="about-lockup lockup-on-dark" src="brand/sagaro-lockup-dark.svg" width={240} alt="Sagaro" />
        <img className="about-lockup lockup-on-light" src="brand/sagaro-lockup.svg" width={240} alt="Sagaro" />
        <img
          className="about-icon"
          src="brand/verdict-64.png"
          srcSet="brand/verdict-64.png 1x, brand/verdict-128.png 2x"
          width={64}
          height={64}
          alt=""
        />
        <h2 className="about-title">{productName}</h2>
        <p className="about-version">
          {info.data ? `Version ${info.data.version}${info.data.commit ? ` · ${info.data.commit}` : ''}` : '\u00a0'}
        </p>
        <p className="about-line">{productLine}</p>
        <ul className="about-links">
          {links.map((l) => (
            <li key={l.url}>
              <a
                href={l.url}
                onClick={(e) => {
                  // The WebView never navigates away: links open in the default browser.
                  e.preventDefault();
                  void rpc.call('shell.openExternal', { url: l.url }).catch(() => {});
                }}
              >
                {l.label}
              </a>
            </li>
          ))}
        </ul>
        <button className="g-btn" onClick={copy} disabled={!info.data}>
          {copied ? 'Copied' : 'Copy version info'}
        </button>
      </div>
    </div>
  );
}
