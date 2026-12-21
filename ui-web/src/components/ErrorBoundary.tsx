import {Component, type ErrorInfo, type ReactNode} from 'react';

interface Props {
  children: ReactNode;
}

interface State {
  error: Error | null;
}

export class ErrorBoundary extends Component<Props, State> {
  state: State = {error: null};

  static getDerivedStateFromError(error: Error): State {
    return {error};
  }

  componentDidCatch(error: Error, info: ErrorInfo): void {
    console.error('Saathi Control Center error:', error, info.componentStack);
  }

  render(): ReactNode {
    if (!this.state.error) return this.props.children;
    return (
      <div
        style={{
          minHeight: '100dvh',
          display: 'grid',
          placeItems: 'center',
          padding: 32,
          fontFamily: 'system-ui, -apple-system, sans-serif',
        }}>
        <div style={{maxWidth: 480, display: 'grid', gap: 12}}>
          <h1 style={{fontSize: 20, fontWeight: 600, margin: 0}}>Saathi Control Center hit an unexpected error</h1>
          <p style={{margin: 0, opacity: 0.78, fontSize: 14}}>{this.state.error.message || 'Unknown UI error'}</p>
          <div>
            <button
              type="button"
              onClick={() => window.location.reload()}
              style={{
                padding: '8px 16px',
                borderRadius: 7,
                border: '1px solid currentColor',
                background: 'transparent',
                cursor: 'pointer',
                fontSize: 14,
              }}>
              Reload Control Center
            </button>
          </div>
        </div>
      </div>
    );
  }
}
