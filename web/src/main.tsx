import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import './styles/gauge/theme.css';
import './styles/gauge/components.css';
import './styles/app.css';
import { App } from './App';
import { initSettings } from './state/settings';

void initSettings();

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
