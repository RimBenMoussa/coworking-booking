import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
// Polices hébergées avec l'application (pas d'appel à Google Fonts) : texte et titres.
import '@fontsource-variable/dm-sans'
import '@fontsource/playfair-display/latin-600.css'
import './index.css'
import App from './App.tsx'

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>,
)
