import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import './styles/tokens.css';
import './styles/gauge/theme.css';
import './styles/gauge/components.css';
import './styles/app.css';
import { App } from './App';
import { initTheme } from './state/theme';

initTheme();

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
