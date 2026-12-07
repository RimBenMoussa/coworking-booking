// Logo : l'étoile à 8 branches des zelliges de Fès (deux carrés croisés), avec un cœur clair.
// La couleur de l'étoile suit `color` et celle du cœur `--logo-center` : voir .logoMark dans Layout.module.css.
export function LogoMark({ className }: { className?: string }) {
  return (
    <svg className={className} viewBox="0 0 32 32" aria-hidden="true" focusable="false">
      <rect x="6" y="6" width="20" height="20" fill="currentColor" />
      <rect x="6" y="6" width="20" height="20" fill="currentColor" transform="rotate(45 16 16)" />
      <circle cx="16" cy="16" r="3.6" style={{ fill: 'var(--logo-center)' }} />
    </svg>
  )
}
