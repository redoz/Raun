// Lint for the report's JavaScript tests. Prettier owns layout; these rules keep the code readable
// in the way formatting cannot: no long run of statements, no deep nesting, no unused leftovers.
// The Playwright rules guard trust: a browser test may not branch around its assertions, forget to
// await one, sleep instead of waiting for a condition, or be skipped and still look green.
const js = require('@eslint/js');
const globals = require('globals');
const playwright = require('eslint-plugin-playwright');

const readability = {
  'max-lines-per-function': ['error', { max: 60, skipBlankLines: true, skipComments: true }],
  'max-statements': ['error', 25],
  'max-depth': ['error', 3],
  'max-nested-callbacks': ['error', 3],
  complexity: ['error', 10],
  'no-unused-vars': ['error', { argsIgnorePattern: '^_' }],
};

module.exports = [
  js.configs.recommended,
  {
    files: ['**/*.js', '**/*.cjs'],
    languageOptions: {
      ecmaVersion: 2024,
      sourceType: 'commonjs',
      // Callbacks passed to page.evaluate run in the browser, so browser globals are allowed too.
      globals: { ...globals.node, ...globals.browser },
    },
    rules: readability,
  },
  {
    files: ['specs/**/*.js', 'support/**/*.js'],
    ...playwright.configs['flat/recommended'],
    rules: {
      ...playwright.configs['flat/recommended'].rules,
      'playwright/missing-playwright-await': 'error',
      'playwright/valid-expect': 'error',
      'playwright/no-conditional-in-test': 'error',
      'playwright/no-conditional-expect': 'error',
      // A fixed wait is allowed only where the delay itself is what a test measures; such a line
      // carries an eslint-disable comment that says so.
      'playwright/no-wait-for-timeout': 'error',
      'playwright/no-skipped-test': 'error',
      'playwright/no-focused-test': 'error',
      'playwright/expect-expect': ['error', { assertFunctionPatterns: ['^expect'] }],
    },
  },
];
