import { readFileSync } from 'node:fs';
import { test, expect, type Locator } from '@playwright/test';
import { stubApi } from './fixtures/api';

// Optional captures come from the read-only Laplace-MCP tests/chess-career.py check.
// The fallback exercises navigation and transport only, never chess calculations.
const capture = process.env.LAPLACE_E2E_CAREER;
const empty = { games: 0, wins: 0, losses: 0, draws: 0, unscored: 0, score: null };
const record = { ...empty, games: 1, unscored: 1 };
const game = { id: 'a'.repeat(32), white: 'Player', black: 'Opponent', result: '*', as_white: true,
  opponent: 'Opponent', start_fen: null, plies: [{ san: 'e4', uci: 'e2e4', white_moved: true,
    fen: 'rnbqkbnr/pppppppp/8/8/4P3/8/PPPP1PPP/RNBQKBNR b KQkq e3 0 1' }] };
const sample = {
  profile: { name: 'Player', overall: record, as_white: record, as_black: empty, ratings: [],
    opponents: [], opponents_total: 0, games: [game], total: 1, offset: 0 },
  replay: game,
  audit: { name: 'Player', candidates: [], pareto_frontier: [], signature_games: [], notable_caveats: [],
    repertoire: [], cross_corpus: [], corpus_profile: { total_games: 1, wins: 0, losses: 0, draws: 0,
      competitive_wins: 0, untimed_wins: 0, flag_while_down_wins: 0, avg_self_hanging_rate: 0,
      avg_opp_hanging_rate: 0, avg_plies: 1, checkmate_wins: 0, syzygy_games: 0, comeback_wins: 0,
      motifs: { forks: 0, pins: 0 } } },
};
const { profile, replay, audit } = capture ? JSON.parse(readFileSync(capture, 'utf8')) : sample;
const url = '/chess/players/' + encodeURIComponent(profile.name);

async function checkPages(region: Locator, count: number) {
  await expect(region.locator('caption')).toContainText(`of ${count} matching in ${count} received`);
  await region.getByLabel('Rows', { exact: true }).selectOption('200');
  for (let i = 0; i < count; i += 200) {
    if (i) await region.getByRole('button', { name: 'Next rows' }).click();
    await expect(region.locator('caption')).toContainText(`rows ${i + 1}–${Math.min(count, i + 200)} of ${count}`);
    await expect(region.locator('tbody tr')).toHaveCount(Math.min(count - i, 200));
  }
  await expect(region.getByRole('button', { name: 'Next rows' })).toBeDisabled();
}

test.beforeEach(async ({ page }) => {
  await stubApi(page);
  await page.route('**/chess/db/game-openings', route => route.fulfill({ status: 503, json: { error: 'Opening lookup unavailable' } }));
  await page.route('**/chess/db/player?**', route => route.fulfill({ json: profile }));
  await page.route('**/chess/db/game?**', route => route.fulfill({ json: replay }));
});

test('a late career result preserves game position, ply, keyboard navigation and Back', async ({ page }) => {
  let requests = 0;
  let finish!: () => void;
  const pending = new Promise<void>(resolve => { finish = resolve; });
  await page.route('**/chess/db/player/audit?**', async route => {
    requests++;
    expect(new URL(route.request().url()).searchParams.get('name')).toBe(profile.name);
    await pending;
    await route.fulfill({ json: audit });
  });
  await page.goto(url);
  const nav = page.getByRole('navigation', { name: 'Player sections' });
  const career = nav.getByRole('button', { name: 'Career analysis' });
  const ply = page.getByRole('slider', { name: 'Scrub through the game' });
  await page.getByRole('button', { name: 'Next move' }).click();
  await expect(ply).toHaveValue('1');
  expect(requests).toBe(0);
  await career.press('Enter');
  await expect(page.getByText(/Waiting \d+s/)).toBeVisible();
  await page.getByRole('button', { name: 'Opening Repertoire' }).click();
  await expect(page).toHaveURL(/analysis=repertoire/);
  await nav.getByRole('button', { name: 'Browse games' }).press('Enter');
  const games = page.locator('#player-games');
  await expect(games).toBeFocused();
  const top = await games.evaluate(e => e.getBoundingClientRect().top);
  finish();
  await expect(page.getByText('Competitive wins', { exact: true })).toBeAttached();
  expect(await games.evaluate(e => e.getBoundingClientRect().top)).toBeCloseTo(top, 0);
  await expect(ply).toHaveValue('1');
  await page.goBack();
  await expect(page.getByRole('button', { name: 'Opening Repertoire' })).toHaveAttribute('aria-pressed', 'true');
  if (capture) {
    await expect(page.getByText(/games evaluated/)).toContainText(audit.coverage.evaluated.toLocaleString('en-US'));
    const analysis = page.getByRole('region', { name: 'Career analysis' });
    await checkPages(analysis.getByRole('region', { name: 'Opening families', exact: true }), audit.repertoire.length);
    await analysis.getByText('What counts toward each result?').click();
    const excluded = analysis.getByRole('link', { name: /^Inspect game / });
    await expect(excluded).toHaveCount(audit.coverage.missing_paths);
    for (const [index, game] of audit.coverage.missing_path_games.entries()) {
      await expect(excluded.nth(index)).toHaveAttribute('href', '/chess/games/' + game.id);
    }
  } else {
    await expect(page.getByText(/coverage of the current profile is unverified/)).toBeVisible();
  }
  for (const name of ['4D Style & GM Kinship', 'Cross-Corpus', 'Best & Signature Games']) {
    await page.getByRole('button', { name, exact: true }).click();
    await expect(page.getByRole('button', { name, exact: true })).toHaveAttribute('aria-pressed', 'true');
  }
  await nav.getByRole('button', { name: 'Replay latest game' }).click();
  await expect(page.locator('#player-replay')).toBeFocused();
  await expect(ply).toHaveValue('1');
  if (capture) {
    const ratings = page.getByRole('region', { name: 'Recorded Elo', exact: true });
    await checkPages(ratings, profile.ratings.length);
    const rating = String(profile.ratings.at(-1).rating);
    await ratings.getByRole('searchbox', { name: 'Find' }).fill(rating);
    await expect(ratings.locator('tbody')).toContainText(rating);
  }
  expect(requests).toBe(1);
});

test('a deep-linked analysis can stop, fail, and retry separately from the record', async ({ page }) => {
  let calls = 0;
  let finish!: () => void;
  const pending = new Promise<void>(resolve => { finish = resolve; });
  await page.route('**/chess/db/player/audit?**', async route => {
    if (++calls === 1) {
      await pending;
      return route.abort();
    }
    if (calls === 2) return route.fulfill({ status: 503, json: { error: 'Career read unavailable' } });
    return route.fulfill({ json: audit });
  });
  await page.goto(url + '?analysis=style');
  await expect(page.getByRole('button', { name: '4D Style & GM Kinship' })).toHaveAttribute('aria-pressed', 'true');
  await expect.poll(() => calls).toBe(1);
  await page.getByRole('button', { name: 'Stop waiting' }).click();
  await expect(page.getByText('Server cancellation is unconfirmed.')).toBeVisible();
  finish();
  const retry = page.getByRole('button', { name: 'Retry career analysis' });
  await retry.click();
  await expect(page.getByRole('alert').filter({ hasText: 'career analysis' })).toBeVisible();
  await retry.click();
  await expect(page.getByText('Competitive wins', { exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Browse games' }).click();
  await expect(page.getByRole('region', { name: 'Games', exact: true })).toBeVisible();
  expect(calls).toBe(3);
});
