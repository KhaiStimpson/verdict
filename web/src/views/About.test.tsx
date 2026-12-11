import { describe, expect, it } from 'vitest';
import { versionInfo } from './About';

describe('Copy version info', () => {
  it('includes the version, commit, OS, runtime, WebView2 and architecture', () => {
    expect(
      versionInfo({
        version: '2.0.0',
        commit: 'abc1234',
        os: 'Windows 10.0.26300.0',
        runtime: '.NET 10.0.1',
        webView: '143.0.3650.0',
        hostArchitecture: 'X64',
      }),
    ).toBe(
      'Sagaro Verdict 2.0.0 (abc1234)\nWindows 10.0.26300.0\n.NET 10.0.1\nWebView2 143.0.3650.0\nArchitecture X64',
    );
  });

  it('leaves out what the host could not tell', () => {
    expect(
      versionInfo({ version: '2.0.0', commit: null, os: null, runtime: null, webView: null, hostArchitecture: 'X64' }),
    ).toBe('Sagaro Verdict 2.0.0\nArchitecture X64');
  });
});
