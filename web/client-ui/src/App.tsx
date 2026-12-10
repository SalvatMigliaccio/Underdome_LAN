import './App.css';
import { it } from './i18n/it';

export function App() {
  return (
    <main className="app">
      <h1 className="app__title">{it.appTitle}</h1>
      <p className="app__subtitle">{it.placeholder}</p>
    </main>
  );
}
