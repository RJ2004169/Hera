import { Component } from "react";
import type { ErrorInfo, ReactNode } from "react";

interface Props {
  children: ReactNode;
  /** Changing this resets the boundary — used to clear the error when the route changes. */
  resetKey?: string;
}

interface State {
  error: Error | null;
  /** The resetKey the current error was recorded under, so a change to it can clear the error. */
  seenKey?: string;
}

/**
 * Stops one broken component from taking the whole application with it.
 *
 * React unmounts the entire tree when a render throws and nothing catches it. That is how a
 * single misplaced hook in the form renderer produced a blank page with no navigation, which
 * survived pressing Back — the URL kept moving while React was no longer running, so nothing
 * short of a full reload brought the app back. The failure was invisible: no message, no
 * indication that anything had gone wrong at all.
 *
 * Containing the error to the routed view keeps the rest of the shell alive and, more
 * importantly, makes the failure say so.
 */
export class ErrorBoundary extends Component<Props, State> {
  state: State = { error: null };

  static getDerivedStateFromError(error: Error): Partial<State> {
    return { error };
  }

  /**
   * Navigating away clears the error; otherwise the boundary would keep showing a stale
   * failure over a page that is perfectly fine.
   *
   * Derived during render rather than in componentDidUpdate — setting state there would
   * render twice for every navigation, and the linter is right to refuse it.
   */
  static getDerivedStateFromProps(props: Props, state: State): State | null {
    if (props.resetKey !== state.seenKey) {
      return { error: null, seenKey: props.resetKey };
    }

    return null;
  }

  componentDidCatch(error: Error, info: ErrorInfo) {
    // Kept as console output rather than swallowed: the stack is the only thing that makes
    // this class of bug diagnosable, and there is no error reporting service wired up yet.
    console.error("Unhandled error in routed view:", error, info.componentStack);
  }

  render() {
    if (!this.state.error) return this.props.children;

    return (
      <div className="error-boundary">
        <h2>This screen ran into a problem</h2>
        <p>
          The rest of the application is still working — use the navigation above to continue,
          or reload the page to try again.
        </p>
        <pre>{this.state.error.message}</pre>
      </div>
    );
  }
}
