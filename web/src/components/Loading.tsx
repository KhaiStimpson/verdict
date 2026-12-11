import { useEffect, useId, useRef, useState } from 'react';
import { tokenMs } from '../styles/motion';

/**
 * Gauge loading timing (Std §9): a loader appears only after loading-delay (300ms), and once
 * shown stays for at least loading-min (400ms), so quick waits show nothing and slow ones don't
 * flicker. Kept free of React so it can be tested with fake timers.
 */
export class DelayedLoading {
  private visible = false;
  private shownAt = 0;
  private timer: ReturnType<typeof setTimeout> | undefined;

  constructor(
    private readonly onChange: (visible: boolean) => void,
    private readonly delay = tokenMs('loading-delay', 300),
    private readonly min = tokenMs('loading-min', 400),
    private readonly now: () => number = () => Date.now(),
  ) {}

  set(loading: boolean) {
    clearTimeout(this.timer);
    if (loading) {
      if (this.visible) return;
      this.timer = setTimeout(() => this.show(), this.delay);
    } else if (this.visible) {
      const left = this.min - (this.now() - this.shownAt);
      if (left <= 0) this.hide();
      else this.timer = setTimeout(() => this.hide(), left);
    }
  }

  dispose() {
    clearTimeout(this.timer);
  }

  private show() {
    this.visible = true;
    this.shownAt = this.now();
    this.onChange(true);
  }

  private hide() {
    this.visible = false;
    this.onChange(false);
  }
}

/** Whether a loader for isLoading should be on screen right now. */
export function useDelayedLoading(isLoading: boolean): boolean {
  const [visible, setVisible] = useState(false);
  const controller = useRef<DelayedLoading | null>(null);
  useEffect(() => {
    controller.current = new DelayedLoading(setVisible);
    return () => controller.current?.dispose();
  }, []);
  useEffect(() => controller.current?.set(isLoading), [isLoading]);
  return visible;
}

/** An indeterminate Gauge progress bar with its written label, shown with the loading timing. */
export function Loading({ loading, label, className }: { loading: boolean; label: string; className?: string }) {
  const visible = useDelayedLoading(loading);
  const id = useId();
  if (!visible) return null;
  return (
    <div className={`loading ${className ?? ''}`} role="status">
      <div id={id} className="loading-label">
        {label}
      </div>
      <div className="g-progress g-progress--indeterminate" role="progressbar" aria-labelledby={id}>
        <span />
      </div>
    </div>
  );
}
