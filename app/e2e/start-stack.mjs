#!/usr/bin/env node
/**
 * E2E full-stack orchestrator (used as Playwright's webServer command).
 *
 * Starts, in order:
 *   1. a throwaway PostgreSQL 16 Docker container (host port 54330),
 *   2. the real .NET API (http://127.0.0.1:5090) pointed at that container and
 *      at temp upload directories under e2e/.artifacts — with the AssemblyAI key
 *      blanked and its URLs pointed at a dead port, so no external transcription
 *      call (or cost) can ever happen,
 *   3. deterministic fixture data seeded via SQL (pages + sermon episodes with
 *      fixed UUIDs, dates, and audio/transcript files on disk),
 *   4. the Vite dev server (http://localhost:5190) proxying /api, /uploads and
 *      /podcast/rss to the API.
 *
 * Stays in the foreground until terminated; on exit it kills the child process
 * groups and removes the container. Ports are fixed and checked up front so the
 * stack never collides with the Aspire/compose dev workflow.
 */
import { spawn, spawnSync, execFileSync } from 'node:child_process'
import fs from 'node:fs'
import net from 'node:net'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const E2E_DIR = path.dirname(fileURLToPath(import.meta.url))
const APP_DIR = path.dirname(E2E_DIR)
const REPO_ROOT = path.dirname(APP_DIR)
const API_PROJECT = path.join(REPO_ROOT, 'server', 'src', 'ChurchWebsite.Api')
const ARTIFACTS = path.join(E2E_DIR, '.artifacts')

const PG_PORT = Number(process.env.E2E_PG_PORT || 54330)
const API_PORT = Number(process.env.E2E_API_PORT || 5090)
const VITE_PORT = Number(process.env.E2E_VITE_PORT || 5190)
const PG_DB = 'church_website_e2e'
const PG_CONTAINER_NAME = `churchwebsite-e2e-pg-${PG_PORT}`

const UPLOADS = path.join(ARTIFACTS, 'uploads')
const AUDIO_DIR = path.join(UPLOADS, 'audio')
const IMAGES_DIR = path.join(UPLOADS, 'images')
const TRANSCRIPTS_DIR = path.join(UPLOADS, 'transcripts')

/** Fixed episode UUIDs — tests navigate to /sermon/<uuid> deterministically. */
const EPISODES = {
  shepherd: '11111111-1111-1111-1111-111111111111',
  weakness: '22222222-2222-2222-2222-222222222222',
  baptism: '33333333-3333-3333-3333-333333333333',
  supper: '44444444-4444-4444-4444-444444444444',
  future: '55555555-5555-5555-5555-555555555555',
}

const log = (msg) => console.log(`[e2e-stack] ${msg}`)
const sleep = (ms) => new Promise((r) => setTimeout(r, ms))

let pgContainerId = null
let apiProcess = null
let viteProcess = null
let shuttingDown = false

function cleanup() {
  if (shuttingDown) return
  shuttingDown = true
  for (const child of [viteProcess, apiProcess]) {
    if (child && child.pid) {
      try {
        child.kill('SIGTERM')
      } catch { /* already gone */ }
    }
  }
  if (pgContainerId) {
    try {
      const rm = spawnSync('docker', ['rm', '-f', PG_CONTAINER_NAME], { encoding: 'utf8' })
      log(`docker rm -f ${PG_CONTAINER_NAME} → status ${rm.status}${rm.stderr ? ` stderr: ${rm.stderr.trim()}` : ''}`)
    } catch (err) {
      log(`docker rm failed: ${err.message}`)
    }
  }
}

process.on('SIGINT', () => { cleanup(); process.exit(0) })
process.on('SIGTERM', () => { cleanup(); process.exit(0) })
process.on('exit', cleanup)

async function fail(msg, logFile) {
  cleanup()
  console.error(`[e2e-stack] FATAL: ${msg}`)
  if (logFile && fs.existsSync(logFile)) {
    console.error(`--- last 40 lines of ${logFile} ---`)
    console.error(fs.readFileSync(logFile, 'utf8').split('\n').slice(-40).join('\n'))
  }
  process.exit(1)
}

function portIsFree(port) {
  return new Promise((resolve) => {
    const srv = net.createServer()
    srv.once('error', () => resolve(false))
    srv.once('listening', () => srv.close(() => resolve(true)))
    srv.listen(port, '127.0.0.1')
  })
}

async function waitForHttp(url, timeoutMs, label) {
  const deadline = Date.now() + timeoutMs
  let lastError = ''
  while (Date.now() < deadline) {
    try {
      const res = await fetch(url)
      if (res.ok) return
      lastError = `HTTP ${res.status}`
    } catch (err) {
      lastError = err.message
    }
    await sleep(500)
  }
  throw new Error(`${label} did not become ready at ${url} within ${timeoutMs}ms (last error: ${lastError})`)
}

function prepareArtifacts() {
  fs.rmSync(ARTIFACTS, { recursive: true, force: true })
  fs.mkdirSync(AUDIO_DIR, { recursive: true })
  fs.mkdirSync(IMAGES_DIR, { recursive: true })
  fs.mkdirSync(TRANSCRIPTS_DIR, { recursive: true })
  fs.mkdirSync(path.join(ARTIFACTS, 'logs'), { recursive: true })

  // Git-tracked default assets the running site serves (header logo + default cover).
  const defaultImages = path.join(API_PROJECT, 'uploads', 'images')
  for (const asset of ['bhpbc-header-footer.svg', 'bhpbc-sermon-placeholder.svg']) {
    const src = path.join(defaultImages, asset)
    if (!fs.existsSync(src)) throw new Error(`Missing default image asset: ${src}`)
    fs.copyFileSync(src, path.join(IMAGES_DIR, asset))
  }

  // Per-episode audio files (a committed ~2.6s silent MP3) so players, download
  // links and enclosure sizes are deterministic.
  const silence = path.join(E2E_DIR, 'fixtures', 'silence.mp3')
  for (const name of ['shepherds-voice.mp3', 'strength-in-weakness.mp3', 'baptism-of-christ.mp3', 'lords-supper.mp3', 'prophecy-conference.mp3']) {
    fs.copyFileSync(silence, path.join(AUDIO_DIR, name))
  }

  fs.writeFileSync(
    path.join(TRANSCRIPTS_DIR, 'shepherds-voice-transcript.txt'),
    [
      'Beloved brethren, let us turn our hearts to the word of God.',
      'The shepherd knoweth his sheep and calleth them each by name.',
      'He goeth before them, and they follow him, for they know his voice.',
      '',
      'This is a deterministic fixture transcript used by the end-to-end tests.',
    ].join('\n'),
    'utf8'
  )
}

function buildSeedSql() {
  const mp3Size = fs.statSync(path.join(AUDIO_DIR, 'shepherds-voice.mp3')).size
  const audio = (name) => path.join(AUDIO_DIR, name)
  const transcriptPath = path.join(TRANSCRIPTS_DIR, 'shepherds-voice-transcript.txt')

  const page = (slug, title, body, contentType, isPublished, showInNav, navTitle) =>
    `(gen_random_uuid(), '${slug}', $mdmd$${title}$mdmd$, $mdbd$${body}$mdbd$, '${contentType}', ${isPublished}, ${showInNav}, $mdnt$${navTitle}$mdnt$, now())`

  const episode = (id, title, speakerTitle, speakerName, description, scripture, series, audioFile, publishedAt, transcriptStatus, transcriptFile, summaryStatus, tags) =>
    `('${id}', $mdt$${title}$mdt$, ${speakerTitle === null ? 'NULL' : `$mdst$${speakerTitle}$mdst$`}, $mdsn$${speakerName}$mdsn$, ` +
    `${description === null ? 'NULL' : `$mdd$${description}$mdd$`}, ${scripture === null ? 'NULL' : `$mds$${scripture}$mds$`}, ${series === null ? 'NULL' : `$mdse$${series}$mdse$`}, ` +
    `'${audio(audioFile)}', '${audioFile}', ${mp3Size}, 'audio/mpeg', '${publishedAt}', now(), now(), ` +
    `'${transcriptStatus}', ${transcriptFile === null ? 'NULL' : `'${transcriptFile}'`}, NULL, NULL, '${summaryStatus}', NULL, NULL)` +
    (tags.length ? `;\nINSERT INTO episode_tags (episode_id, tag) VALUES ${tags.map((t) => `('${id}', '${t}')`).join(', ')}` : '')

  return `
DELETE FROM episode_tags;
DELETE FROM podcast_episodes;
DELETE FROM pages;

INSERT INTO pages (id, slug, title, body, content_type, is_published, show_in_nav, nav_title, updated_at) VALUES
  ${page('home', 'Welcome to Our Church',
    '<p>Brentwood Hills Primitive Baptist Church is a small congregation in East Fort Worth, Texas, seeking to worship God in spirit and in truth.</p><h2>Service Times</h2><ul><li>Sunday School &mdash; 9:30 AM</li><li>Worship &amp; Communion &mdash; 10:30 AM</li></ul><p>All are welcome to join us.</p>',
    'wysiwyg', 'TRUE', 'TRUE', 'Welcome')},
  ${page('about-us', 'About Us',
    '<p>Our church is committed to the doctrines of grace, the ordinances of the gospel, and fellowship among believers.</p><p>We are affiliated with the Primitive Baptist tradition and hold to the faith once delivered to the saints.</p>',
    'wysiwyg', 'TRUE', 'TRUE', 'About')},
  ${page('visit-us', 'Visit Us',
    '## Planning Your Visit\n\nWe gather every **Sunday morning** for worship.\n\n- Sunday School: 9:30 AM\n- Worship: 10:30 AM\n\n> *Come as you are.*',
    'markdown', 'TRUE', 'TRUE', 'Visit')},
  ${page('community', 'Community', '<p>Outreach and community life at our church.</p>', 'wysiwyg', 'TRUE', 'FALSE', 'Community')},
  ${page('draft-page', 'Draft Page', '<p>This page is not ready for the public.</p>', 'wysiwyg', 'FALSE', 'TRUE', 'Draft Page')};

INSERT INTO podcast_episodes (id, title, speaker_title, speaker_name, description, scripture, series_name, audio_file_path, audio_file_name, audio_file_size, audio_content_type, published_at, created_at, updated_at, transcript_status, transcript_file_path, assemblyai_transcript_id, transcript_error, summary_status, summary_error, cover_image_path) VALUES
  ${episode(EPISODES.shepherd, "The Shepherd's Voice", 'Elder', 'John Miller',
    'A reverent meditation on the Good Shepherd, drawing comfort from the words of Christ in the tenth chapter of John. The shepherd knoweth his sheep and calleth them each by name.',
    'John 10:1-18', 'Gospel of John', 'shepherds-voice.mp3', '2026-11-01T14:00:00Z', 'completed', transcriptPath, 'completed', ['shepherd', 'comfort'])};

INSERT INTO podcast_episodes (id, title, speaker_title, speaker_name, description, scripture, series_name, audio_file_path, audio_file_name, audio_file_size, audio_content_type, published_at, created_at, updated_at, transcript_status, transcript_file_path, assemblyai_transcript_id, transcript_error, summary_status, summary_error, cover_image_path) VALUES
  ${episode(EPISODES.weakness, 'Strength in Weakness', null, 'James Parker', null, '2 Corinthians 12:9', 'Second Corinthians', 'strength-in-weakness.mp3', '2026-10-04T14:00:00Z', 'none', null, 'none', ['grace'])};

INSERT INTO podcast_episodes (id, title, speaker_title, speaker_name, description, scripture, series_name, audio_file_path, audio_file_name, audio_file_size, audio_content_type, published_at, created_at, updated_at, transcript_status, transcript_file_path, assemblyai_transcript_id, transcript_error, summary_status, summary_error, cover_image_path) VALUES
  ${episode(EPISODES.baptism, 'Baptism of Christ', 'Elder', 'John Miller', 'The baptism of our Lord by John in the Jordan River.', 'Matthew 3:13-17', 'Gospel of Matthew', 'baptism-of-christ.mp3', '2025-03-09T14:00:00Z', 'none', null, 'none', [])};

INSERT INTO podcast_episodes (id, title, speaker_title, speaker_name, description, scripture, series_name, audio_file_path, audio_file_name, audio_file_size, audio_content_type, published_at, created_at, updated_at, transcript_status, transcript_file_path, assemblyai_transcript_id, transcript_error, summary_status, summary_error, cover_image_path) VALUES
  ${episode(EPISODES.supper, "The Lord's Supper", 'Deacon', 'Robert Hall', null, null, null, 'lords-supper.mp3', '2024-07-07T14:00:00Z', 'none', null, 'none', [])};

INSERT INTO podcast_episodes (id, title, speaker_title, speaker_name, description, scripture, series_name, audio_file_path, audio_file_name, audio_file_size, audio_content_type, published_at, created_at, updated_at, transcript_status, transcript_file_path, assemblyai_transcript_id, transcript_error, summary_status, summary_error, cover_image_path) VALUES
  ${episode(EPISODES.future, 'Prophecy Conference', 'Brother', 'Thomas Ward', 'A future event that must stay hidden from public lists.', null, null, 'prophecy-conference.mp3', '2030-01-01T14:00:00Z', 'none', null, 'none', [])};
`
}

async function startPostgres() {
  log(`removing any stale container ${PG_CONTAINER_NAME}`)
  spawnSync('docker', ['rm', '-f', PG_CONTAINER_NAME], { stdio: 'ignore' })

  log(`starting postgres:16 on host port ${PG_PORT}`)
  const id = execFileSync('docker', [
    'run', '-d', '--rm', '--name', PG_CONTAINER_NAME,
    '-e', 'POSTGRES_PASSWORD=postgres',
    '-e', `POSTGRES_DB=${PG_DB}`,
    '-p', `127.0.0.1:${PG_PORT}:5432`,
    'postgres:16',
  ], { encoding: 'utf8' }).trim()
  pgContainerId = id

  const deadline = Date.now() + 90_000
  while (Date.now() < deadline) {
    const ready = spawnSync('docker', ['exec', id, 'pg_isready', '-U', 'postgres', '-d', PG_DB], { stdio: 'ignore' })
    if (ready.status === 0) {
      log('postgres is ready')
      return
    }
    await sleep(500)
  }
  throw new Error('postgres container did not become ready within 90s')
}

async function seedDatabase() {
  log('seeding fixture data')
  const sql = buildSeedSql()
  const result = spawnSync(
    'docker',
    ['exec', '-i', pgContainerId, 'psql', '-U', 'postgres', '-d', PG_DB, '-v', 'ON_ERROR_STOP=1'],
    { input: sql, encoding: 'utf8' }
  )
  if (result.status !== 0) {
    throw new Error(`psql seeding failed:\n${result.stdout}\n${result.stderr}`)
  }
  fs.writeFileSync(path.join(ARTIFACTS, 'seed.sql'), sql, 'utf8')
  log('seeding complete')
}

async function startApi() {
  const logFile = path.join(ARTIFACTS, 'logs', 'api.log')
  const out = fs.openSync(logFile, 'w')
  log(`starting API on http://127.0.0.1:${API_PORT} (logs: ${logFile})`)

  // NOT detached: children stay in the orchestrator's process group so
  // Playwright's webServer teardown (group SIGTERM) reaches dotnet/vite and
  // their children directly. cleanup() below is the fallback for the docker
  // container and any stragglers.
  apiProcess = spawn('dotnet', ['run', '--project', API_PROJECT, '--no-launch-profile'], {
    cwd: API_PROJECT,
    stdio: ['ignore', out, out],
    env: {
      ...process.env,
      ASPNETCORE_ENVIRONMENT: 'Development',
      ASPNETCORE_URLS: `http://127.0.0.1:${API_PORT}`,
      ConnectionStrings__churchwebsite: `Host=127.0.0.1;Port=${PG_PORT};Database=${PG_DB};Username=postgres;Password=postgres`,
      ConnectionStrings__DefaultConnection: `Host=127.0.0.1;Port=${PG_PORT};Database=${PG_DB};Username=postgres;Password=postgres`,
      Storage__AudioPath: AUDIO_DIR,
      Storage__PublicPath: '/uploads/audio',
      Storage__ImagesPath: IMAGES_DIR,
      Storage__ImagesPublicPath: '/uploads/images',
      Storage__TranscriptPath: TRANSCRIPTS_DIR,
      Storage__TranscriptPublicPath: '/uploads/transcripts',
      Storage__DefaultCoverImage: 'bhpbc-sermon-placeholder.svg',
      // Blank key + dead URLs: guarantees no AssemblyAI call or cost, even
      // though the seeded episodes all sit in terminal transcript states.
      AssemblyAI__ApiKey: '',
      AssemblyAI__BaseUrl: 'http://127.0.0.1:9',
      AssemblyAI__LlmGatewayUrl: 'http://127.0.0.1:9',
    },
  })
  apiProcess.on('exit', (code) => {
    if (!shuttingDown) fail(`API process exited unexpectedly with code ${code}`, logFile)
  })

  try {
    // Readiness via a real endpoint: DbInitializer (schema + admin/home seed)
    // has completed by the time the API answers.
    await waitForHttp(`http://127.0.0.1:${API_PORT}/api/site-info`, 300_000, 'API')
  } catch (err) {
    await fail(err.message, logFile)
  }
  log('API is ready')
}

async function startVite() {
  const logFile = path.join(ARTIFACTS, 'logs', 'vite.log')
  const out = fs.openSync(logFile, 'w')
  log(`starting Vite dev server on http://localhost:${VITE_PORT} (logs: ${logFile})`)

  // Spawn vite directly (not via `npm run dev`, which interposes npm + sh
  // wrappers whose SIGTERM does not reliably reach the actual server process).
  const viteJs = path.join(APP_DIR, 'node_modules', 'vite', 'bin', 'vite.js')
  viteProcess = spawn(process.execPath, [viteJs], {
    cwd: APP_DIR,
    stdio: ['ignore', out, out],
    env: {
      ...process.env,
      PORT: String(VITE_PORT),
      VITE_API_PROXY_TARGET: `http://127.0.0.1:${API_PORT}`,
    },
  })
  viteProcess.on('exit', (code) => {
    if (!shuttingDown) fail(`Vite process exited unexpectedly with code ${code}`, logFile)
  })

  try {
    await waitForHttp(`http://localhost:${VITE_PORT}/`, 120_000, 'Vite dev server')
  } catch (err) {
    await fail(err.message, logFile)
  }
  log('Vite is ready')
}

async function main() {
  // Playwright tears its webServer down with an uncatchable SIGKILL to the whole
  // process group, so this script's handlers usually never run and the Postgres
  // container is orphaned. Self-heal: always remove a stale container by name
  // BEFORE the port checks (child API/Vite processes don't survive the group
  // kill since they are spawned in-group).
  spawnSync('docker', ['rm', '-f', PG_CONTAINER_NAME], { stdio: 'ignore' })

  for (const [port, label] of [[PG_PORT, 'PostgreSQL'], [API_PORT, 'API'], [VITE_PORT, 'Vite']]) {
    if (!(await portIsFree(port))) {
      await fail(`Port ${port} (${label}) is already in use by something other than a stale e2e Postgres container (which was just auto-removed). Stop the conflicting process or set E2E_PG_PORT/E2E_API_PORT/E2E_VITE_PORT to free ports.`)
    }
  }

  prepareArtifacts()
  await startPostgres()
  await startApi()
  await seedDatabase()
  await startVite()

  // Sanity check: the seeded data is visible through the API before tests start.
  const nav = await (await fetch(`http://127.0.0.1:${API_PORT}/api/pages/nav`)).json()
  const episodes = await (await fetch(`http://127.0.0.1:${API_PORT}/api/podcast/episodes`)).json()
  if (nav.length !== 3 || episodes.length !== 4) {
    await fail(`Seed verification failed: expected 3 nav pages and 4 public episodes, got ${nav.length} and ${episodes.length}`)
  }

  log(`stack ready — UI: http://localhost:${VITE_PORT} | API: http://127.0.0.1:${API_PORT} | DB: 127.0.0.1:${PG_PORT}`)
  log('waiting for Playwright to finish (SIGTERM shuts the stack down)...')
}

main().catch((err) => fail(err.stack || String(err)))
