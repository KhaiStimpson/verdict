import { useApp } from '../state/store';

/**
 * Says when the open dump's pins and notes are saved somewhere unexpected, or some can't be read.
 * The status region is always there, so screen readers announce a notice when it appears.
 */
export function WorkspaceNotice() {
  const notice = useApp((s) => s.dump?.workspaceNotice);
  const dismiss = useApp((s) => s.dismissWorkspaceNotice);
  return (
    <div role="status">
      {notice && (
        <div className="g-callout callout-row workspace-notice">
          <span>{notice}</span>
          <button className="g-btn g-btn--ghost" onClick={dismiss}>
            Dismiss
          </button>
        </div>
      )}
    </div>
  );
}
