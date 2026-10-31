// The registry booking journey: one patient seen as a registry row, a domain object and the
// opaque key pat-42. Its card shows how lanes are named, how step titles and logs reference
// resources, and how a step's timing strip discloses its prerequisites.
const { test, expect } = require('../support/fixtures');
const { MATRIX_VIEWPORT, SAMPLE } = require('../support/resource-matrix');
const { cardGridGeometry, mentionStyles, logReferenceStyles } = require('../support/resource-matrix-measure');

test.use({ viewport: MATRIX_VIEWPORT });

async function openRegistryCard(openReport) {
  const card = (await openReport()).card(SAMPLE.registryBooking);
  await card.open();
  return card;
}

const patientLane = (card) => card.root.getByRole('button', { name: /^Jane, Patient\./ });
const titleMentions = (card) => card.root.locator('.dn .message-resource');
const timingStrips = (card) => card.root.locator('.step-entry:not(.step-lifecycle) .step-gantt');
const relatedSteps = (card) => card.root.locator('.step-entry.dependency-related');

test.describe("a step's timing strip", () => {
  test('replaces the dependency pixels, one strip per ordinary step', async ({ openReport }) => {
    const card = await openRegistryCard(openReport);

    await expect(card.root.locator('.step-dependency-pixels'), 'timing replaces the unreadable pixels').toHaveCount(0);
    await expect(timingStrips(card), 'each ordinary step has an integrated timing strip').toHaveCount(5);
  });

  test('marks the direct prerequisites on hover', async ({ openReport }) => {
    const card = await openRegistryCard(openReport);

    await timingStrips(card).nth(2).hover();

    expect(await relatedSteps(card).count()).toBeGreaterThan(0);
  });

  test('marks the same prerequisites on keyboard focus', async ({ openReport, page }) => {
    const card = await openRegistryCard(openReport);

    await page.mouse.move(1, 1);
    await timingStrips(card).nth(2).focus();

    expect(await relatedSteps(card).count()).toBeGreaterThan(0);
  });

  test('lists the prerequisites by step name on click, without opening the logs', async ({ openReport }) => {
    const card = await openRegistryCard(openReport);

    await timingStrips(card).nth(2).click();

    expect(await card.root.locator('.step-prerequisites:not([hidden]) .predecessor-link').count()).toBeGreaterThan(0);
    await expect(card.root.locator('.step-entry:not(.step-lifecycle).open'), 'logs stay closed').toHaveCount(0);
  });
});

test("the patient's lane is named by its label and keeps its key in the tooltip", async ({ openReport }) => {
  const card = await openRegistryCard(openReport);

  await expect(patientLane(card), 'the column uses LabelFor rather than its opaque key').toHaveCount(1);
  expect(await patientLane(card).getAttribute('title'), 'the tooltip keeps the stable identity').toContain(
    'Patient: pat-42',
  );
});

test('every resource mention in the step titles is a reference, the key and slot included', async ({ openReport }) => {
  const card = await openRegistryCard(openReport);

  await expect(titleMentions(card), 'all eight resource mentions are interactive references').toHaveCount(8);
  const texts = await titleMentions(card).allTextContents();
  expect(texts).toContain('pat-42');
  expect(texts).toContain('slot 01');
});

for (const colorScheme of ['light', 'dark']) {
  test(`title references keep the text colour and get a subdued lane-coloured underline (${colorScheme})`, async ({
    openReport,
    page,
  }) => {
    const card = await openRegistryCard(openReport);
    await page.emulateMedia({ colorScheme });

    const mentions = await mentionStyles(titleMentions(card));
    for (const mention of mentions) {
      const detail = JSON.stringify(mention);
      expect(mention.text, `a reference uses the normal title colour: ${detail}`).toBe(mention.normal);
      // The underline is tinted towards the lane colour, but stays closer to the muted text.
      expect(mention.tintDistance, `the underline is tinted: ${detail}`).toBeGreaterThan(0);
      expect(mention.tintDistance, `the underline is subdued: ${detail}`).toBeLessThan(mention.resourceDistance * 0.8);
      expect(mention, 'a solid underline at the intended position, without a button border').toMatchObject({
        line: 'underline',
        pattern: 'solid',
        offset: '2px',
        thickness: '1px',
        border: '0px',
      });
      expect(mention.phaseText, 'the phase word keeps its phase colour').not.toBe(mention.normal);
      expect(mention.phaseLine, 'the phase word is not decorated').toBe('none');
    }
    expect(new Set(mentions.map((mention) => mention.underline)).size, 'resources keep distinct underlines').toBe(3);
  });

  test(`log references look like the title references of the same resource (${colorScheme})`, async ({
    openReport,
    page,
  }) => {
    const card = await openRegistryCard(openReport);
    await page.emulateMedia({ colorScheme });

    const references = await logReferenceStyles(card.root);
    expect(references.length, 'the registry journey has resource references in its logs').toBeGreaterThan(0);
    for (const reference of references) {
      expect(reference.color, 'a log reference has a resource colour').toBeTruthy();
      expect(reference.color).toBe(reference.titleColor);
      expect(reference.underline).toBe(reference.titleUnderline);
      expect(reference).toMatchObject({ line: 'underline', pattern: 'solid' });
    }
  });
}

test('clicking the registration ID highlights every mention of the patient', async ({ openReport }) => {
  const card = await openRegistryCard(openReport);

  await titleMentions(card).filter({ hasText: 'pat-42' }).click();

  await expect(
    card.root.locator('.dn .message-resource.hl'),
    'all five patient mentions across the journey',
  ).toHaveCount(5);
});

test('selecting a lane marks related resources without moving headers, text or rows', async ({ openReport }) => {
  const card = await openRegistryCard(openReport);
  const unselected = await cardGridGeometry(card.root);

  await patientLane(card).click();
  expect(
    await card.root.locator('.matrix-reference').count(),
    'column selection marks related resources',
  ).toBeGreaterThan(0);
  expect(await cardGridGeometry(card.root), 'selecting a lane moves nothing').toEqual(unselected);

  await patientLane(card).click();
  expect(await cardGridGeometry(card.root), 'clearing the selection keeps the same geometry').toEqual(unselected);
});
