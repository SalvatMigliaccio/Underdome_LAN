import '@underdome/design-system/base.css';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from './App';
import { loadShellBridge } from './bridge/shellBridge';

const rootElement = document.getElementById('root');
if (rootElement === null) {
  throw new Error('Elemento #root mancante in index.html');
}
const root = createRoot(rootElement);

// Il ponte si crea prima del rendering, così il primo `shellInfo` della shell non va perso (piano 043, par. 5.2).
void loadShellBridge().then((bridge) => {
  root.render(
    <StrictMode>
      <App bridge={bridge} />
    </StrictMode>,
  );
});
