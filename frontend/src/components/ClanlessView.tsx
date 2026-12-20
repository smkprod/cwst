import { useEffect, useState } from 'react'
import { Icon } from './ui/Icon'
import { SectionHead } from './ui/Section'
import { api } from '../lib/api'
import type { AppConfig, ClanOverview, PlayerProfile } from '../types'
import { useT } from '../lib/i18n'
import { haptic, shareToTelegram, botStartLink } from '../lib/telegram'
import { useBotUsername } from '../lib/botUsername'
import { RecruitToggle } from './RecruitToggle'
import { TopPlayersTeaser } from './TopPlayersTeaser'
import { RegionTopCard } from './RegionTopCard'
import { BotTourCard } from './BotTourCard'
import { CreatorChallengeScreen } from './ChallengeView'
import { OPEN_CHALLENGE } from '../lib/promo'
import { MyStatsView, type BattlesView, type MeSection } from './MyStatsView'
import { MoreView } from './MoreView'
import { ModeHeader, TabBar, usePlusState, type BarTab } from './AppChrome'
import { DecksHub, PlayHub, TrainerHub, type DecksSection, type PlaySection } from './PlayerHub'
import { OPEN_TRAINER } from '../lib/trainer'
import { OPEN_DECKS, useQuestsSeen } from '../lib/quests'
import { QuestsCard } from './QuestsCard'
import { Showcase } from './Showcase'
import { RETIRED_DUELS, hiddenTabs, moreInBar, withShop } from '../lib/menu'
import type { MenuTab } from '../types'

export type SoloTab = 'me' | 'decks' | 'trainer' | 'play' | 'clan' | 'more' | 'creatorChallenge' | 'shop'

/** Почему у игрока нет экрана войны: клан не подключён или у подключённого нет войны. */
export type SoloReason = 'noClan' | 'noWar'

/**
 * Приложение игрока без войны клана: клан не подключён, клана нет вовсе или у
 * подключённого сейчас нет войны.
 *
 * Раньше это был отдельный экран-тупик с профилем и просьбой подключить клан.
 * Теперь это то же приложение для игрока: разбор своих боёв первым, мета топа,
 * поиск, «Ещё» с языком и Плюсом. Клан — одна из вкладок, а не условие входа.
 */
export function ClanlessView({ reason = 'noClan', initialTab = 'me', meSection = 'battles', battlesView = 'history', openMatchId = null, decksInitial, playInitial, showStudio = false, challengeCode = null, config = null, onConfigChanged }: {
  reason?: SoloReason
  initialTab?: SoloTab
  meSection?: MeSection
  battlesView?: BattlesView
  openMatchId?: number | null
  /** С какого раздела открыть колоды и соревнования - по ссылке из бота. */
  decksInitial?: DecksSection
  playInitial?: PlaySection
  /** «Студия» блогера — по праву, а не по выбору владельца. Клан блогеру не обязателен. Живёт в «Ещё». */
  showStudio?: boolean
  /** Челлендж блогера из ссылки со стрима (startapp=ch_<код>) — экран initialTab='creatorChallenge'. */
  challengeCode?: string | null
  /** Для Аллеи славы в «Ещё». */
  config?: AppConfig | null
  onConfigChanged?: () => void
} = {}) {
  const { t } = useT()
  const botUsername = useBotUsername()
  const [tab, setTab] = useState<SoloTab>(initialTab)
  const plus = usePlusState()
  const [play, setPlay] = useState<{ initial?: PlaySection; key: number }>({ initial: playInitial, key: 0 })
  useEffect(() => {
    const go = () => { setPlay(p => ({ initial: 'challenge', key: p.key + 1 })); setTab('play') }
    window.addEventListener(OPEN_CHALLENGE, go)
    return () => window.removeEventListener(OPEN_CHALLENGE, go)
  }, [])
  useEffect(() => {
    const go = () => setTab('trainer')
    window.addEventListener(OPEN_TRAINER, go)
    return () => window.removeEventListener(OPEN_TRAINER, go)
  }, [])
  useEffect(() => {
    const go = () => setTab('decks')
    window.addEventListener(OPEN_DECKS, go)
    return () => window.removeEventListener(OPEN_DECKS, go)
  }, [])
  const questsSeen = useQuestsSeen()

  const [profile, setProfile] = useState<PlayerProfile | null>(null)
  const [overview, setOverview] = useState<ClanOverview | null>(null)
  const [profileState, setProfileState] = useState<'loading' | 'ready' | 'error'>('loading')

  useEffect(() => {
    let alive = true

    ;(async () => {
      try {
        const me = await api.getMe()
        const p = await api.getPlayerProfile(me.playerTag)
        if (!alive) return
        setProfile(p)
        setProfileState('ready')

        // Клан игрока в самой игре — отдельный запрос, и его провал не должен
        // уносить с собой уже загруженный профиль
        if (p.clanTag) {
          try {
            const o = await api.getClanOverview(p.clanTag)
            if (alive) setOverview(o)
          } catch { /* рейтинг недоступен — покажем экран без него */ }
        }
      } catch {
        if (alive) setProfileState('error')
      }
    })()

    return () => { alive = false }
  }, [])

  const switchTab = (next: SoloTab) => {
    setTab(next)
    window.scrollTo(0, 0)
  }

  const shareInstructions = () => {
    haptic('medium')
    shareToTelegram(t.clanless.shareText, botStartLink())
  }

  const hasPlus = Boolean(plus?.active || plus?.isSponsor || plus?.unlocked)
  // Без клана - тот же режим игрока, что и у всех, плюс вкладка «Клан» с подключением
  // Что владелец спрятал - в «Ещё»; «Донат» - яркой кнопкой посередине
  const hidden = hiddenTabs(config)
  const body: BarTab<SoloTab>[] = [
    { id: 'me', icon: 'user', label: t.tabs.profile, badge: questsSeen ? undefined : 'dot' },
    { id: 'decks', icon: 'cards', label: t.tabs.decks },
    { id: 'trainer', icon: 'target', label: t.tabs.trainer, badge: plus && !hasPlus ? 'plus' : undefined },
    { id: 'play', icon: 'ticket', label: RETIRED_DUELS ? t.tabs.challenge : t.tabs.play },
    { id: 'clan', icon: 'castle', label: t.clanless.tabClan },
  ]
  const shop: BarTab<SoloTab> | null = hidden.has('shop')
    ? null : { id: 'shop', icon: 'gem', label: t.tabs.shop, shop: 'plus' }
  const tabs: BarTab<SoloTab>[] = [
    ...withShop(body.filter(x => !hidden.has(x.id as MenuTab)), shop),
    { id: 'more', icon: 'gear', label: t.tabs.more },
  ]

  return (
    <>
      <main className="with-tabbar fade-in">
        {tab !== 'creatorChallenge' && tab !== 'shop' && <ModeHeader mode="player" plus={plus} />}
        {tab === 'shop' && <Showcase embedded initialTab="plus" onClose={() => setTab('me')} />}
        {tab === 'me' && (
          <div className="fade-in">
            <QuestsCard />
            <MyStatsView defaultSection={meSection} battlesView={battlesView} openMatchId={openMatchId} />
          </div>
        )}

        {tab === 'decks' && <DecksHub initial={decksInitial} />}
        {tab === 'trainer' && <TrainerHub />}
        {tab === 'play' && <PlayHub key={play.key} initial={play.initial} />}

        {tab === 'clan' && (
          <div className="fade-in">
            {reason === 'noWar' ? (
              <section className="card connect-banner connect-banner-ok">
                <SectionHead icon="hourglass" tone="green" title={t.clanless.noWarTitle} className="mx-connect-head" />
                <p className="muted small" style={{ margin: 0 }}>{t.clanless.noWarText}</p>
              </section>
            ) : (
              <ConnectBanner profile={profile} overview={overview} onShare={shareInstructions} />
            )}
            {profileState === 'error' && (
              <p className="center muted small" style={{ marginTop: 8 }}>{t.clanless.profileError}</p>
            )}

            {reason === 'noClan' && <section className="card">
              <SectionHead icon="list" tone="violet" title={t.clanless.stepsTitle} />
              <ol className="setup-steps">
                <li>{t.clanless.step1}</li>
                <li>{t.clanless.step2}</li>
                <li>{t.clanless.step3}</li>
              </ol>
              {botUsername && (
                <button className="btn btn-nudge" style={{ width: '100%', marginTop: 10 }} onClick={shareInstructions}>
                  <Icon name="send" size={16} /> {t.clanless.shareBtn}
                </button>
              )}
            </section>}

            <BotTourCard />

            {overview && <RegionTopCard overview={overview} />}

            <TopPlayersTeaser />

            <p className="muted small" style={{ textAlign: 'center', margin: '16px 0 12px' }}>
              {t.clanless.orRecruit}
            </p>
            <RecruitToggle />
          </div>
        )}

        {tab === 'creatorChallenge' && challengeCode && (
          <CreatorChallengeScreen code={challengeCode} onBack={() => switchTab('me')} />
        )}
        {tab === 'more' && (
          <MoreView canManage={false} isLeader={false} onOpenNotifications={() => { /* уведомления — у клана */ }}
            config={config} onConfigChanged={onConfigChanged} showStudio={showStudio}
            hide={moreInBar(hidden)} />
        )}
      </main>

      <TabBar tabs={tabs} active={tab} onSelect={switchTab} />
    </>
  )
}

/**
 * Главное сообщение экрана: клан существует, но бот его не видит. Пишем это словами
 * самого игрока — «твой клан», с названием, — и сразу даём кнопку, которая отправит
 * инструкцию главе за него.
 */
function ConnectBanner({ profile, overview, onShare }: {
  profile: PlayerProfile | null; overview: ClanOverview | null; onShare: () => void
}) {
  const { t } = useT()
  const botUsername = useBotUsername()

  // Игрок вообще без клана в игре — просить его «подключить клан» бессмысленно.
  // Ему нужен клан, а не бот, поэтому и текст другой.
  if (profile && !profile.clanTag) {
    return (
      <section className="card connect-banner">
        <SectionHead icon="castle" tone="violet" title={t.clanless.noClanTitle} className="mx-connect-head" />
        <p className="muted small" style={{ margin: '4px 0 0' }}>{t.clanless.noClanText}</p>
      </section>
    )
  }

  // Клан уже подключён, а экран всё ещё этот — значит игрок пока не привязан к клану
  // внутри бота. Врать «подключи клан» в такой ситуации нельзя.
  if (overview?.connected) {
    return (
      <section className="card connect-banner connect-banner-ok">
        <SectionHead icon="checkCircle" tone="green" title={t.clanless.connectedTitle} className="mx-connect-head" />
        <p className="muted small" style={{ margin: 0 }}>{t.clanless.connectedText}</p>
      </section>
    )
  }

  return (
    <section className="card connect-banner">
      <SectionHead icon="castle" tone="violet" className="mx-connect-head"
        title={overview?.clanName
          ? `${t.clanless.bannerPrefix} «${overview.clanName}» ${t.clanless.bannerSuffix}`
          : t.clanless.heroTitle} />
      <p className="muted small" style={{ margin: '4px 0 0' }}>{t.clanless.bannerAsk}</p>

      {overview && (
        <div className="connect-stats">
          <span><Icon name="swords" size={14} /> {overview.warTrophies}</span>
          {overview.memberCount != null && <span><Icon name="users" size={14} /> {overview.memberCount}/50</span>}
          {overview.countryName && <span><Icon name="globe" size={14} /> {overview.countryName}</span>}
        </div>
      )}

      {botUsername && (
        <button className="btn btn-nudge" style={{ width: '100%', marginTop: 10 }} onClick={onShare}>
          <Icon name="send" size={16} /> {t.clanless.askLeader}
        </button>
      )}
    </section>
  )
}
