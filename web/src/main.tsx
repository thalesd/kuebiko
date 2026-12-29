import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from './App';
import { connectLive, LiveContext } from './live';
import './styles.css';

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <LiveContext value={connectLive()}>
      <App />
    </LiveContext>
  </StrictMode>,
);
