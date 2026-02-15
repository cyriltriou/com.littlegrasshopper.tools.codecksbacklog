# Codecks Backlog System (Editor Window)

## Canonical Documentation

Ce document est la source de verite pour l'outil Codecks Backlog.
Le fichier miroir sous `Assets/Game/Docs/Tools/Codecks_Backlog_System.md`
redirige vers ce document.

## Menu

`Tools/Roguelite Survivor/Codecks Backlog/Codecks Backlog System`

## But

Gerer le backlog de developpement dans Codecks depuis Unity sans impact sur le runtime du jeu.

## Portee

- Suivre les taches de dev referencees dans `Assets/Game/Docs/Backlog.md` (liste legere).
- (Optionnel) importer depuis `Assets/Game/Docs/ActionPlan.md` si besoin.
- Lire les cards Codecks existantes.
- Creer et modifier les cards.
- Synchroniser les statuts et un cache local Editor.

## Contraintes architecture

- Code outil uniquement sous `Packages/com.littlegrasshopper.tools.codecksbacklog/`.
- Aucune dependance vers `Assets/Game/Runtime/`.
- Aucun appel a des systemes gameplay, scene flow, combat, timeline ou dev console runtime.
- Build joueur non impacte (assemblies `CodecksBacklog.Core` et `CodecksBacklog.Editor` en Editor-only).

## Conception technique

### Couches techniques

1. `Editor Window` (UI Toolkit): actions `Import`, `Connect`, `Pull`, `Push`.
2. `Domain Model`: items backlog, statut local/remote, moteur de diff.
3. `Markdown Adapter` (`Backlog.md` / `ActionPlan.md`): import markdown en lecture seule.
4. `Codecks API Adapter`: query + dispatch sur API Codecks.
5. `Sync Service`: orchestration pull/push et resolution explicite des conflits.
6. `Local Cache`: persistance `ScriptableObject` pour lecture rapide dans l'Editor.

### Flux MVP

1. Charger config, token et cache.
2. Importer les taches depuis `Backlog.md`.
3. Connecter a Codecks et verifier l'acces au compte/deck.
4. `Pull` pour recuperer les cards remote.
5. `Push` pour creer/mettre a jour les cards liees a `externalKey`.
6. `Write Backlog` pour exporter le cache local vers `Backlog.md` (source locale).
7. `Normalize Backlog` pour harmoniser `Backlog.md` (ordre des sections, phases compactees, sous-taches en checkboxes, indentation 2 espaces).

### Regles de sync

- `Backlog.md` est la source locale des taches (checkboxes).
- Les sous-taches sont representees via des checkbox imbriquees (indentation 2 espaces) dans `Backlog.md`.
- Pour conserver le statut par item (notamment pour les sous-taches), `Write Backlog` ajoute `<!-- backlog-status:... -->` sur chaque ligne.
- `Write Backlog` permet de mettre a jour `Backlog.md` a partir du cache (apres un `Pull`).
- Codecks est la source distante.
- Les conflits de statut sont signales avant push.
- Cle de liaison via marqueur dans le contenu card:
  `<!-- codecks-backlog-key:<externalKey> -->`
- Parent optionnel (pour reconstruire une hierarchie depuis le remote):
  `<!-- backlog-parent:<parentExternalKey> -->`
- Par defaut, seules les cards qui contiennent ce marqueur sont considerees "trackees" par l'outil.
- Optionnel: activer `includeCardsWithoutBacklogKey` dans la config pour inclure aussi les cards sans marqueur
  (utile pour lister un deck existant). Dans ce mode, une cle fallback est generee depuis le `cardId`:
  `codecks:card:<cardId>`.
  - Cette option est aussi accessible directement dans la fenetre via le toggle "Include cards without backlog key".

### Workflow recommande (statut + commit)

- Debut de travail:
  - passer la tache a `InProgress` dans `Backlog.md`,
  - lancer `Push` pour refléter le statut dans Codecks.
- Fin de travail:
  - valider le changement (tests ou validation manuelle explicite),
  - passer la tache a `Done` au moment du commit,
  - inclure une reference issue GitHub dans le commit (`refs #<issueNumber>` ou `closes #<issueNumber>`),
  - lancer `Push` pour refléter l'etat final dans Codecks.
- Optionnel: activer `autoPushStatusOnChange` pour planifier automatiquement un `Push`
  apres `Import Backlog` ou modification de statut local.
  Le delai est regle par `autoPushDebounceMs` (anti-spam).
- Avec `autoPushStatusOnChange` (status-only), le declenchement auto ne se fait
  que s'il existe au moins un item deja lie (card existante) avec un statut
  local different du statut distant.
- Optionnel: activer `autoPushFullSyncOnChange` pour un auto-sync complet
  (create + update) apres `Import Backlog` ou modification locale.
  - Garde-fou: `autoPushMaxCreatePerRun` bloque l'auto-sync si trop de creations
    seraient necessaires en un seul run.
  - Le mode manuel `Push` n'est pas impacte par ce garde-fou.

### Project scope (multi-deck)

- `projectScope` (config): scope optionnel pour `Connect`/`Pull`/`Push`.
- Si `projectScope` est renseigne, l'outil ne considere que les decks appartenant a ce projet Codecks.
- Valeurs acceptees: `project.name` ou `project.publicPath` (et en pratique, le `projectId` fonctionne aussi).

### Deck scope (multi-deck)

- `deckScope` (config): liste optionnelle de decks a inclure pour `Connect`/`Pull`/`Push` (un deck par ligne).
- Si `projectScope` est renseigne, `deckScope` est evalue *dans ce projet*.
- Valeurs acceptees par deck:
  - `title` (ex: `Design Level`)
  - `spaceId` (ex: `25` dans une URL de deck `.../decks/25-design-level`)
  - segment URL complet (ex: `25-design-level`)
- Si `deckScope` est vide:
  - avec `projectScope`: tous les decks du projet
  - sans `projectScope`: tous les decks du compte
- `targetDeckId` / `targetDeckSlug`: deck par defaut utilise pour les creations de cards (push "Create").

## Contrat Codecks

- Authentification: token API via `Authorization: Bearer <token>` et `X-Auth-Token: <token>`.
- Header compte: `X-Account: <accountSlug>`.
- Query endpoint utilise:
  `POST https://api.codecks.io/` avec body JSON `{"query": ...}`
- Projection query MVP:
  `account.name`, `decks.title/spaceId/project(name/publicPath)`, `cards.title/status/content`.
- Les IDs `account/deck/card` sont resolves depuis les cles des maps normalisees retournees par l'API.
- Eviter les champs imbriques `id` et `slug` dans la query (peut provoquer un `500` cote Codecks).
- Dispatch endpoints utilises:
  - `POST https://api.codecks.io/dispatch/cards/create`
  - `POST https://api.codecks.io/dispatch/cards/update`
- Retry/backoff sur `403`, `429` et `5xx` (sur `429`, respecte `Retry-After` ou le message `retry in N seconds`).

## Mapping statut

| Statut outil Unity | Statut Codecks |
| --- | --- |
| `NotStarted` | `not_started` |
| `InProgress` | `started` |
| `Standby` | `started` (limitation API MVP) |
| `Done` | `done` |

## Donnees lues

- `Assets/Game/Docs/Backlog.md`
- API Codecks (cards, decks)
- Config locale:
  `Assets/BacklogTools/CodecksBacklog/Config/CodecksBacklogConfig.asset`

## Donnees ecrites

- Cards Codecks (`title`, `content`, `status`, `deckId`).
- `Assets/Game/Docs/Backlog.md` (via `Write Backlog`).
- Cache local:
  `Assets/BacklogTools/CodecksBacklog/Cache/CodecksBacklogCache.asset`
- Token en local via `EditorPrefs`.

## Validation

- Compilation asmdef sans fuite Runtime->Editor.
- Tests EditMode pour parser, mapping et diff sync.
- Smoke test manuel:
  - ouvrir fenetre,
  - sauver token,
  - importer Backlog,
  - connecter,
  - pull,
  - modifier un statut local,
  - push.

## Notes

- Le format exact de query/dispatch Codecks peut evoluer.
- Les endpoints sont centralises dans la config pour adaptation rapide.

## Preparation package

- Structure UPM active:
  `Packages/com.littlegrasshopper.tools.codecksbacklog/`.
- Layout courant:
  `Runtime/`, `Editor/`, `Tests/`, `Documentation~/`.
- Assets de travail projet (config/cache) sous:
  `Assets/BacklogTools/CodecksBacklog/`.
- Eviter toute dependance projet dans la couche metier pour faciliter la migration.
