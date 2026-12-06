// Lint for the report's own script, src/Raun/Reporting/Html/script. `npm run lint` runs ESLint in that
// folder with this file, because ESLint only reads files below the folder it runs in.
//
// The files are plain scripts that share one scope, so ESLint, which reads one file at a time, cannot
// see that another file calls a function. It is told: a top-level name another file mentions counts as
// used, and one that nothing mentions is an error. Undefined and twice-declared names are TypeScript's
// job (tsconfig.report.json). The limits on function size are for the tests; this code predates them.
import fs from 'node:fs';
import path from 'node:path';
import js from '@eslint/js';

const folder = path.resolve(import.meta.dirname, '../../src/Raun/Reporting/Html/script');

/** Each file's code by name, without its comment lines. */
const code = new Map(
  fs
    .readdirSync(folder)
    .filter((name) => name.endsWith('.js'))
    .map((name) => [name, fs.readFileSync(path.join(folder, name), 'utf8').replace(/^\s*\/\/.*$/gm, '')]),
);

/** Matches the top-level names of `file` that another file mentions. */
function usedElsewhere(file) {
  const others = [...code.keys()].filter((name) => name !== file).map((name) => code.get(name));
  const declared = [...code.get(file).matchAll(/^(?:async )?(?:function|const|let) (\w+)/gm)].map(([, name]) => name);
  const used = declared.filter((name) => others.some((text) => new RegExp(`\\b${name}\\b`).test(text)));
  return `^(${used.join('|')})$`;
}

export default [
  js.configs.recommended,
  {
    languageOptions: { sourceType: 'script' },
    linterOptions: { reportUnusedDisableDirectives: 'error' },
    rules: {
      'no-undef': 'off',
      'no-empty': ['error', { allowEmptyCatch: true }],
      'no-var': 'error',
      'prefer-const': 'error',
      eqeqeq: ['error', 'always', { null: 'ignore' }],
    },
  },
  ...[...code.keys()].map((file) => ({
    files: [file],
    rules: { 'no-unused-vars': ['error', { varsIgnorePattern: usedElsewhere(file) }] },
  })),
];
