import type { ExpoConfig } from 'expo/config';

// Whoever builds this supplies their own values, in the environment or in app/.env (see .env.example).
// Everything here ends up inside the app, where anyone can read it: no secrets.
const env = (name: string, otherwise: string) => process.env[name]?.trim() || otherwise;

const ID = env('APP_ID', 'com.example.planetime');

const config: ExpoConfig = {
  name: env('APP_NAME', 'Planetime'),
  slug: 'planetime',
  version: '0.1.0',
  orientation: 'default',
  icon: './assets/icon.png',
  scheme: 'planetime',
  userInterfaceStyle: 'automatic',
  ios: {
    bundleIdentifier: ID,
    appleTeamId: process.env.APPLE_TEAM_ID?.trim() || undefined,
    supportsTablet: true,
    icon: './assets/planetime.icon',
    config: { usesNonExemptEncryption: false },
    infoPlist: {
      NSAppTransportSecurity: { NSAllowsLocalNetworking: true },
      CADisableMinimumFrameDurationOnPhone: true,
    },
  },
  android: {
    package: ID,
    adaptiveIcon: {
      backgroundColor: '#0D0D0D',
      backgroundImage: './assets/android-background.png',
      foregroundImage: './assets/android-foreground.png',
      monochromeImage: './assets/android-monochrome.png',
    },
  },
  web: { bundler: 'metro', output: 'single', favicon: './assets/icon.png' },
  plugins: [
    ['expo-router', { root: './src/app', sitemap: false }],
    [
      'expo-splash-screen',
      {
        backgroundColor: '#0D0D0D',
        image: './assets/splash.png',
        imageWidth: 220,
        // Android cuts the splash to a circle 192 wide.
        android: { imageWidth: 164 },
      },
    ],
    [
      'expo-location',
      {
        locationWhenInUsePermission:
          'Shows where you are on the map, so you can see what is flying overhead.',
        locationAlwaysAndWhenInUsePermission: false,
        locationAlwaysPermission: false,
      },
    ],
    // Before MapLibre's own: the last one to change the Podfile is the first one here.
    './modules/planetime-planes/plugin.js',
    '@maplibre/maplibre-react-native',
    'expo-image',
    'expo-secure-store',
    'expo-web-browser',
    'expo-status-bar',
    'expo-sqlite',
    'expo-build-properties',
  ],
  experiments: { typedRoutes: true, reactCompiler: true },
};

export default config;
