import { expect, it } from 'vitest';
import { samePath } from './format';

it('samePath ignores case and never matches a missing path', () => {
  expect(samePath('C:\\Dumps\\App.dmp', 'c:\\dumps\\app.DMP')).toBe(true);
  expect(samePath('C:\\a.dmp', 'C:\\b.dmp')).toBe(false);
  expect(samePath(undefined, undefined)).toBe(false);
  expect(samePath('', '')).toBe(false);
});
