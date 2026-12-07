// Photos de l'interface publique (licence Pexels, sources dans le README).
// Vite les copie dans le build avec un nom versionné.
import type { Space } from './types'
import accueil from './assets/photos/accueil.webp'
import openSpace from './assets/photos/open-space.webp'
import terrasse from './assets/photos/terrasse.webp'
import phoneBox from './assets/photos/phone-box.webp'
import phoneBoxDuo from './assets/photos/phone-box-duo.webp'
import salleSpark from './assets/photos/salle-spark.webp'
import salleNexus from './assets/photos/salle-nexus.webp'
import salleSummit from './assets/photos/salle-summit.webp'
import reserver from './assets/photos/reserver.webp'
import abonnement from './assets/photos/abonnement.webp'
import contact from './assets/photos/contact.webp'

export interface Photo {
  src: string
  alt: string
}

export const photos = {
  accueil: { src: accueil, alt: 'Grand espace de travail chaleureux, bureaux et lumières tamisées' },
  reserver: { src: reserver, alt: 'Personne travaillant sur un ordinateur portable, dans un bureau clair' },
  abonnement: { src: abonnement, alt: 'Personne concentrée sur son ordinateur, à un bureau lumineux' },
  contact: { src: contact, alt: 'Personne au téléphone à un bureau entouré de plantes' },
} satisfies Record<string, Photo>

const parEspace: { prefix: string; photo: Photo }[] = [
  { prefix: 'Open Space', photo: { src: openSpace, alt: 'Open Space : des postes de travail côte à côte, parquet et lumière naturelle' } },
  { prefix: 'Terrasse', photo: { src: terrasse, alt: 'Personne travaillant sur un ordinateur portable en terrasse, la ville en arrière-plan' } },
  { prefix: 'Phone box Duo', photo: { src: phoneBoxDuo, alt: 'Cabines insonorisées où l’on passe des appels assis' } },
  { prefix: 'Phone box', photo: { src: phoneBox, alt: 'Cabines téléphoniques vitrées dans un couloir' } },
  { prefix: 'Salle Spark', photo: { src: salleSpark, alt: 'Petite salle de réunion avec tableau blanc et chaises blanches' } },
  { prefix: 'Salle Nexus', photo: { src: salleNexus, alt: 'Salle de réunion vitrée avec une table en bois et des fauteuils' } },
  { prefix: 'Salle Summit', photo: { src: salleSummit, alt: 'Grande salle de réunion avec écran et chaises orange' } },
]

// Photo d'un espace, choisie par son nom. Un espace renommé ou ajouté garde une photo de son type.
export function spacePhoto(space: Space): Photo {
  const found = parEspace.find((p) => space.name.startsWith(p.prefix))
  if (found) return found.photo
  if (space.type === 'Cabine') return { src: phoneBox, alt: '' }
  if (space.type === 'SallePrivee') return { src: salleNexus, alt: '' }
  return { src: openSpace, alt: '' }
}
