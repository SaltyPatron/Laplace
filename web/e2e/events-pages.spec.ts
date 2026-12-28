import { expect, test } from '@playwright/test';
import { stubApi } from './fixtures/api';

const date = '2026-12-01T00:00:00Z';
test('session and event pages survive Back, independent failures and a new event on an older session', async ({page}) => {
  await stubApi(page, {signedIn:true});
  const events = Array.from({length:201}, (_,i) => ({
    id:'e'+i, title:'Event '+i, created_at:date, entrants:0, format:'league', status:'registration',
    session: i===0 ? 's200' : null, session_linked:i<2, session_title:i===0 ? 'Session 200' : null,
  }));
  const sessions = Array.from({length:201}, (_,i) => ({id:'s'+i, title:'Session '+i, created_at:date, covered_until:null}));
  const posted: unknown[] = [];
  let fail = true;
  await page.route('**/v1/competitions**', r => {
    const u = new URL(r.request().url());
    const offset = Number(u.searchParams.get('offset'));
    const meta = { offset, page_size:200, has_more:!offset };
    if (u.pathname.endsWith('/formats'))
      return r.fulfill({json:{formats:[{id:'league', title:'League',summary:'League play'}],session_hours:24,free_entrants:8}});
    if (u.pathname.endsWith('/sessions')) {
      if (offset && fail) {
        fail=false;
        return r.fulfill({status:503,json:{error:{message:'Session lookup failed'}}});
      }
      return r.fulfill({json:{...meta,sessions:sessions.slice(offset,offset+200)}});
    }
    if (r.request().method()==='POST') {
      posted.push(r.request().postDataJSON());
      return r.fulfill({status:503,json:{error:{message:'Host unavailable'}}});
    }
    return r.fulfill({json:{...meta,competitions:events.slice(offset,offset+200),retention:{frozen:false}}});
  });
  await page.goto('/events?eventsOffset=200');
  const eventNav=page.getByRole('navigation',{name:'Events pages'});
  const sessionNav=page.getByRole('navigation',{name:'Sessions pages'});
  await expect(page.getByText('Event 200',{exact:true})).toBeVisible();
  await expect(eventNav.getByRole('button',{name:'Next'})).toBeDisabled();
  await eventNav.getByRole('button',{name:'Previous'}).click();
  await expect(page.getByRole('row',{name:/Event 0 Session 200/})).toBeVisible();
  await expect(page.getByRole('row',{name:/Event 1 Session unavailable/})).toBeVisible();
  await expect(page.getByRole('row',{name:/Event 2 Standalone/})).toBeVisible();
  await sessionNav.getByRole('button',{name:'Next'}).click();
  await expect(page.getByText(/Session lookup failed/)).toBeVisible();
  await expect(page.getByRole('row',{name:/Event 0 Session 200/})).toBeVisible();
  await page.getByRole('button',{name:/retry|try again/i}).first().click();
  await expect(sessionNav).toContainText('201–201');
  const picker=page.getByRole('combobox',{name:'Session',exact:true});
  await picker.selectOption('s200');
  await page.goBack();
  await expect(sessionNav).toContainText('1–200');
  await expect(picker).toHaveValue('s200');
  await page.getByPlaceholder('Friday sweeper').fill('Retained selection');
  await page.getByRole('button',{name:'Create event'}).click();
  await expect(page.getByText(/Host unavailable/)).toBeVisible();
  expect(posted).toEqual([{title:'Retained selection',format:'league',session:'s200'}]);
  await expect(picker).toHaveValue('s200');
});
