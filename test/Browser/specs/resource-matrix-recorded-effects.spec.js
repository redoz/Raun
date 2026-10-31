// How recorded effects and relationships the sample does not produce on its own appear in the
// matrix: three inputs to one action, relationships produced by Update or Read, repeated reads,
// custom action names, and one pair of resources related twice. Each test renders a one-scenario
// fixture (see support/resource-matrix.js) and opens its card.
const { test, expect } = require('../support/fixtures');
const {
  WIDE_VIEWPORT,
  SAMPLE,
  threeInputFixture,
  producerEffectFixture,
  differingTitleSnapshotFixture,
  repeatedReadFixture,
  customActionFixture,
  laterConsumptionFixture,
} = require('../support/resource-matrix');
const {
  STRAIGHT_PATH,
  connectionBundle,
  connectionLabels,
  focusedSnapshot,
} = require('../support/resource-matrix-measure');

test.use({ viewport: WIDE_VIEWPORT });

/** Renders `model` as `name`, opens the card of the scenario titled `title`, and returns it. */
async function openFixture(openReport, { model, name, title = SAMPLE.travelReminder }) {
  const card = (await openReport({ model, name })).card(title);
  await card.open();
  return card;
}

test('three inputs form an evenly spaced, straight bundle centred on the action row', async ({
  openReport,
  sample,
  page,
}) => {
  await openFixture(openReport, { model: threeInputFixture(sample), name: 'resource-matrix-three-inputs' });

  const { starts, cellCenter, paths } = await connectionBundle(page);

  expect(starts).toHaveLength(3);
  expect(starts[1]).toBeGreaterThan(starts[0]);
  expect(Math.abs(starts[2] - starts[1] - (starts[1] - starts[0])), 'evenly spaced').toBeLessThan(0.1);
  expect(Math.abs(starts[1] - cellCenter), 'centred on the action row').toBeLessThan(1);
  for (const path of paths) expect(path, 'straight').toMatch(STRAIGHT_PATH);
});

for (const effect of ['Update', 'Read']) {
  test(`a relationship produced by ${effect} keeps its connection`, async ({ openReport, sample, page }) => {
    await openFixture(openReport, {
      model: producerEffectFixture(sample, effect),
      name: `resource-matrix-${effect.toLowerCase()}-relationship`,
    });

    const labels = await connectionLabels(page);
    expect(labels.some((label) => label.includes(`Patient → ${effect}`))).toBe(true);
  });
}

test('inspecting an action shows its event snapshot, even when its title holds a different one', async ({
  openReport,
  sample,
  page,
}) => {
  const { model, eventSnapshot } = differingTitleSnapshotFixture(sample);
  await openFixture(openReport, { model, name: 'resource-matrix-snapshot-fixture' });

  await page.getByRole('button', { name: /^Update Patient:.*Show evidence/ }).click();

  expect(await focusedSnapshot(page)).toBe(eventSnapshot);
});

test('a resource read twice in one step keeps both snapshots, without timestamps or an extra panel', async ({
  openReport,
  sample,
  page,
}) => {
  const { model, step } = repeatedReadFixture(sample);
  await openFixture(openReport, { model, name: 'resource-matrix-event-snapshots' });
  const row = page
    .locator('.step-entry')
    .filter({ has: page.locator('.matrix-event') })
    .first();
  const events = row.locator('.matrix-event');

  await expect(row.locator('.step-body,.step-logs-toggle'), 'events alone create no expansion panel').toHaveCount(0);
  await expect(events, 'both captured states remain').toHaveCount(2);
  for (const [index, version] of [1, 2].entries()) {
    await events.nth(index).focus();
    expect(await focusedSnapshot(page)).toBe(JSON.stringify({ Version: version }));
    expect(
      await page.locator('.resource-hover-event').textContent(),
      'the inspector shows the action, without a step-relative timestamp',
    ).toBe(step.effects[index].actionName ?? step.effects[index].effect);
    expect(await events.nth(index).getAttribute('aria-label'), 'nor does the accessible label').not.toContain(
      'from step start',
    );
    await page.keyboard.press('Escape');
  }
});

test('custom action names show as text, stay separate when equal, and keep their effect', async ({
  openReport,
  sample,
  page,
}) => {
  await openFixture(openReport, { model: customActionFixture(sample), name: 'custom-actions' });
  const approvals = page.locator('.matrix-event').filter({ hasText: 'Approve <now>' });

  await expect(approvals, 'equal action labels remain separate recorded effects').toHaveCount(2);
  await expect(approvals.first(), 'custom names preserve effect semantics').toHaveAttribute(
    'data-matrix-effect',
    'Update',
  );
  await expect(page.locator('.matrix-event').filter({ hasText: 'Audited' }), 'default custom names show').toHaveCount(
    1,
  );
  await approvals.first().focus();
  expect(await page.locator('.resource-hover-event').textContent()).toMatch(/Approve <now>/);
  await page.screenshot({ path: test.info().outputPath('custom-actions.png'), fullPage: true });
});

test('a pair of resources related twice keeps a connection for each relationship', async ({
  openReport,
  sample,
  page,
}) => {
  const { model, reference } = laterConsumptionFixture(sample);
  await openFixture(openReport, { model, name: 'relationship-history', title: SAMPLE.registryBooking });

  const labels = await connectionLabels(page);
  const target = `${reference.targetType} ${reference.targetKey} `;
  expect(
    labels.some((label) => label.startsWith(`${target}Patient → Create`)),
    'the original reference keeps its connection',
  ).toBe(true);
  expect(
    labels.some((label) => label.startsWith(`${target}Payer → Update`)),
    'the later consumption of the same pair keeps its own connection',
  ).toBe(true);
});
