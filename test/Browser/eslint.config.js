// Lint for the report's JavaScript tests. Prettier owns layout; these rules keep the code readable
// in the way formatting cannot: no long run of statements, no deep nesting, no unused leftovers.
const js = require('@eslint/js');
const globals = require('globals');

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
];
