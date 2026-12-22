import { describe, expect, it } from 'vitest';
import { keyOf, uri } from './entities';

describe('entity URIs', () => {
  // The same strings are asserted against C#'s EntityUri in PinsAndReportTests.
  it('match the host for names with punctuation', () => {
    expect(uri.request("GET /Orders(all)/it's*!")).toBe('request/GET%20%2FOrders%28all%29%2Fit%27s%2A%21');
    expect(uri.type('List<int>')).toBe('type/List%3Cint%3E');
  });

  it('read back to the name', () => {
    expect(keyOf(uri.request("GET /Orders(all)/it's*!"))).toBe("GET /Orders(all)/it's*!");
  });
});
