import { useApp } from '../state/store';

/**
 * Says when a pin or note couldn't be saved, on whichever screen it happened.
 * A note's text can be copied from here, because its field may be gone.
 * The alert region is always there, so screen readers announce a failure when it appears.
 */
export function PinNotice() {
  const error = useApp((s) => s.pinError);
  const dismiss = useApp((s) => s.dismissPinError);
  return (
    <div role="alert">
      {error && (
        <div className="g-callout g-callout--crit callout-row workspace-notice">
          <span>{error.message}</span>
          {error.note && (
            <button className="g-btn copy-note" onClick={() => void navigator.clipboard?.writeText(error.note ?? '')}>
              Copy note
            </button>
          )}
          <button className="g-btn g-btn--ghost" onClick={dismiss}>
            Dismiss
          </button>
        </div>
      )}
    </div>
  );
}
