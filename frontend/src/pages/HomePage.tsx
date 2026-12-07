import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { ErrorAlert, Loading } from '../components/common'
import { useApi } from '../useApi'
import { formatMoney } from '../format'
import { photos, spacePhoto } from '../photos'
import type { Space, SpacesResponse, SpaceType, TariffType } from '../types'
import styles from './HomePage.module.css'

const sections: { type: SpaceType; title: string; intro: string }[] = [
  { type: 'PostePartage', title: 'Postes partagés', intro: "Installez-vous quand vous voulez : tarif court, journée ou nuit selon l'heure d'arrivée." },
  { type: 'Cabine', title: 'Phone box', intro: 'Pour un appel ou une visio au calme. Facturé par heure entamée.' },
  { type: 'SallePrivee', title: 'Salles privées', intro: 'Réunions, ateliers, formations : envoyez une demande, on vous répond avec un devis.' },
]

const steps = [
  {
    title: 'Réservez en ligne',
    text: 'Choisissez un espace et une heure. Pas de compte à créer : votre nom et votre mobile suffisent. Vous recevez un code de réservation.',
  },
  {
    title: "Arrivez à l'heure",
    text: "Votre place est gardée 15 minutes, et vous pouvez arriver jusqu'à 30 minutes en avance. Un empêchement ? L'annulation est gratuite.",
  },
  {
    title: 'Payez en partant',
    text: "Le prix dépend du temps passé : tarif court, journée ou nuit selon votre heure d'arrivée. En espèces ou par carte.",
  },
]

// Nombre de minutes écoulées depuis l'affichage de la page, mis à jour toutes les 15 secondes.
// Il fait avancer l'horloge sans redemander l'heure au serveur.
function useMinutesSinceMount() {
  const [mountedAt] = useState(() => Date.now())
  const [now, setNow] = useState(mountedAt)
  useEffect(() => {
    const id = setInterval(() => setNow(Date.now()), 15_000)
    return () => clearInterval(id)
  }, [])
  return Math.floor((now - mountedAt) / 60_000)
}

// Horloge de Fès : on part de l'heure renvoyée par le serveur (seule référence, voir format.ts)
// et on y ajoute les minutes écoulées. Même règle que PricingService : arrivée entre 20:00 et 05:59 = tarif nuit.
function FesClock({ spaces, localNow }: { spaces: Space[] | null; localNow: string | null }) {
  const elapsed = useMinutesSinceMount()

  if (!localNow || !spaces) {
    return (
      <div className={styles.clock} aria-hidden="true">
        <span className={styles.clockTime}>--:--</span>
      </div>
    )
  }

  const minutes = (Number(localNow.slice(11, 13)) * 60 + Number(localNow.slice(14, 16)) + elapsed) % (24 * 60)
  const time = `${String(Math.floor(minutes / 60)).padStart(2, '0')}:${String(minutes % 60).padStart(2, '0')}`
  const isNight = minutes >= 20 * 60 || minutes < 6 * 60

  const openSpace = spaces.find((s) => s.type === 'PostePartage')
  const price = (type: TariffType) => openSpace?.tariffs.find((t) => t.type === type)?.amount

  let offer = ''
  if (openSpace && isNight && price('Nuit') !== undefined) {
    offer = `Si vous arrivez maintenant, c'est le tarif nuit : ${formatMoney(price('Nuit')!)} à l'${openSpace.name}, jusqu'au matin.`
  } else if (openSpace && price('Court') !== undefined && price('Journee') !== undefined) {
    offer = `Si vous arrivez maintenant : ${formatMoney(price('Court')!)} pour moins de 6 h à l'${openSpace.name}, ${formatMoney(price('Journee')!)} pour la journée.`
  }

  return (
    <div className={styles.clock} data-moment={isNight ? 'nuit' : 'jour'}>
      <p className={styles.clockLabel}>{isNight ? "C'est la nuit à Fès" : "C'est la journée à Fès"}</p>
      <time className={styles.clockTime} dateTime={time}>
        {time}
      </time>
      <p className={styles.clockOffer}>{offer || 'Ouvert maintenant, comme à toute heure.'}</p>
    </div>
  )
}

function SpaceCard({ space }: { space: Space }) {
  const link = space.onQuote ? `/devis?espace=${space.id}` : `/reserver?espace=${space.id}`
  const photo = spacePhoto(space)
  return (
    <article className={styles.spaceCard}>
      <img className={styles.spacePhoto} src={photo.src} alt={photo.alt} width={900} height={600} loading="lazy" />
      <div className={styles.spaceHead}>
        <h3>{space.name}</h3>
        <span className={styles.capacity}>
          {space.type === 'PostePartage' ? `${space.capacity} places` : `${space.capacity} pers. max`}
        </span>
      </div>
      <p className={styles.description}>{space.description}</p>
      <ul className={styles.prices}>
        {space.onQuote ? (
          <li>
            <span>Tarif</span>
            <strong>Sur devis</strong>
          </li>
        ) : (
          space.tariffs.map((t) => (
            <li key={t.id}>
              <span>{t.label}</span>
              <strong>{formatMoney(t.amount)}</strong>
            </li>
          ))
        )}
      </ul>
      <Link to={link} className="btn btn-secondary btn-block">
        {space.onQuote ? 'Demander un devis' : `Réserver ${space.name}`}
      </Link>
    </article>
  )
}

export default function HomePage() {
  const { data, error, loading } = useApi<SpacesResponse>('/api/spaces')

  return (
    <>
      <section className={styles.hero}>
        <div className={`container ${styles.heroGrid}`}>
          <div>
            <h1>Votre espace de travail à Fès, de jour comme de nuit</h1>
            <p className={styles.heroText}>
              Open Space, terrasse panoramique, phone box et salles de réunion. Réservez en une minute, sans compte, et
              payez sur place au moment de partir.
            </p>
            <div className={styles.heroActions}>
              <Link to="/reserver" className="btn">
                Réserver une place
              </Link>
              <Link to="/ma-reservation" className="btn btn-secondary">
                Retrouver ma réservation
              </Link>
            </div>
          </div>
          <FesClock spaces={data?.spaces ?? null} localNow={data?.localNow ?? null} />
        </div>
      </section>

      <div className="container page">
        <ErrorAlert message={error} />
        {loading && <Loading />}
        {data &&
          sections.map((section) => (
            <section key={section.type} className={styles.section}>
              <div className={styles.sectionHead}>
                <h2>{section.title}</h2>
                <p>{section.intro}</p>
              </div>
              <div className="grid grid-3">
                {data.spaces
                  .filter((s) => s.type === section.type)
                  .map((space) => (
                    <SpaceCard key={space.id} space={space} />
                  ))}
              </div>
            </section>
          ))}

        <section className={styles.section} aria-labelledby="etapes">
          <div className={styles.sectionHead}>
            <h2 id="etapes">Comment ça marche</h2>
          </div>
          <ol className={styles.steps}>
            {steps.map((step) => (
              <li key={step.title}>
                <h3>{step.title}</h3>
                <p>{step.text}</p>
              </li>
            ))}
          </ol>
        </section>
      </div>

      {data && (
        <section className={styles.subscription}>
          <div className={`container ${styles.subscriptionInner}`}>
            <img
              className={styles.subscriptionPhoto}
              src={photos.abonnement.src}
              alt={photos.abonnement.alt}
              width={1200}
              height={800}
              loading="lazy"
            />
            <div>
              <h2>Abonnement mensuel</h2>
              <p>
                Accès illimité à l'Open Space et à la Terrasse pendant un mois, de jour comme de nuit. Les phone box et
                les salles restent payantes.
              </p>
            </div>
            <div className={styles.subscriptionPrice}>
              <span className={styles.price}>{formatMoney(data.subscriptionPrice)}</span>
              <span>par mois</span>
              <Link to="/abonnement" className="btn">
                S'abonner
              </Link>
            </div>
          </div>
        </section>
      )}
    </>
  )
}

