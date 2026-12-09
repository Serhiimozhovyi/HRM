// @ts-check
const eslint = require('@eslint/js');
const tseslint = require('typescript-eslint');
const angular = require('angular-eslint');

module.exports = tseslint.config(
  { ignores: ['dist/**', 'tmp/**', '.angular/**', 'node_modules/**', 'projects/api/src/lib/generated/**', 'projects/portal-api/src/lib/generated/**', 'scripts/**'] },
  {
    files: ['**/*.ts'],
    extends: [eslint.configs.recommended, tseslint.configs.recommended, tseslint.configs.stylistic, angular.configs.tsRecommended],
    processor: angular.processInlineTemplates,
    rules: {
      '@angular-eslint/directive-selector': ['error', { type: 'attribute', prefix: ['app', 'ui', 'has', 'portal'], style: 'camelCase' }],
      '@angular-eslint/component-selector': ['error', { type: 'element', prefix: ['app', 'ui', 'portal'], style: 'kebab-case' }],
      '@angular-eslint/prefer-on-push-component-change-detection': 'warn',
      '@typescript-eslint/consistent-type-definitions': 'off',
    },
  },
  {
    // атрибутні компоненти дизайн-системи (button[uiButton])
    files: ['projects/ui/src/lib/button/button.ts'],
    rules: { '@angular-eslint/component-selector': 'off' },
  },
  {
    files: ['**/*.html'],
    extends: [angular.configs.templateRecommended, angular.configs.templateAccessibility],
    rules: {},
  },
);
