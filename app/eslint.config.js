// https://docs.expo.dev/guides/using-eslint/
const { defineConfig } = require('eslint/config');
const expoConfig = require('eslint-config-expo/flat');
const eslintConfigPrettier = require('eslint-config-prettier');

module.exports = defineConfig([
  expoConfig,
  // Turn off ESLint rules that conflict with Prettier formatting.
  eslintConfigPrettier,
  // TypeScript resolves imports already, and unlike this rule it knows the .ios and .android files.
  { rules: { 'import/no-unresolved': 'off' } },
  {
    ignores: [
      'dist/*',
      'public/*',
      'node_modules/*',
      '.claude/*',
      '.expo/*',
      'expo-env.d.ts',
      'android/*',
      'ios/*',
    ],
  },
  // src/core is pure TypeScript (AGENTS.md): no React, React Native or Expo imports, so it
  // runs and tests anywhere.
  {
    files: ['src/core/**'],
    rules: {
      'no-restricted-imports': [
        'error',
        {
          paths: [
            { name: 'react', message: 'src/core must stay pure (no React).' },
            { name: 'react-native', message: 'src/core must stay pure (no React Native).' },
          ],
          patterns: [
            {
              group: [
                'react-native/*',
                'react-native-*',
                'expo',
                'expo-*',
                '@expo/*',
                '@/ui/*',
                '@/app/*',
              ],
              message: 'src/core must stay pure (no React Native, Expo or UI imports).',
            },
          ],
        },
      ],
    },
  },
]);
