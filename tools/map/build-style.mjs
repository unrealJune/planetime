// Writes the dark and light MapLibre styles from one definition, for any OpenMapTiles-schema source.
//
// The map is the quiet layer: it says where, and the aircraft say what. So it has few classes, low
// contrast, no points of interest and no buildings, and it holds up when a source stops at zoom 10.
// No layer has a symbol-sort-key: MapLibre draws every distinct key of every tile on its own, and a continent's names took
// half of a phone's drawing thread. What comes first in the data wins a collision, and both tiles and airports come by rank.
// __TOKENS__ are filled in by the server (src/Planetime.Server/Map).
import fs from 'node:fs';
import path from 'node:path';

const OUT = path.resolve(import.meta.dirname, '../../server/src/Planetime.Server/Assets/map');

const themes = {
  dark: {
    land: '#233549', urban: '#293c52', wood: '#0d454c', grass: '#1a414b', sand: '#2f3f4c', ice: '#3b4f63',
    water: '#15264f', river: '#1d3470', border: '#7f96ab', roadMinor: '#33485d', road: '#3f566c', roadMajor: '#567085',
    label: '#b9c8d4', labelSoft: '#8b9fb0', halo: '#1f3043', waterLabel: '#6f8fca', runway: '#a9bccb',
    shieldText: '#dfe8ef', airport: '#c6d5e0',
  },
  light: {
    land: '#f1f3f1', urban: '#e8ebeb', wood: '#d3e6da', grass: '#e0ece0', sand: '#efeadb', ice: '#ffffff',
    water: '#b9d7ea', river: '#a8cce4', border: '#8d9aa5', roadMinor: '#e1e5e7', road: '#d3dade', roadMajor: '#bcc7ce',
    label: '#43525e', labelSoft: '#6f7f8b', halo: '#f6f8f6', waterLabel: '#4f83a8', runway: '#7b8b97',
    shieldText: '#ffffff', airport: '#4b5b67',
  },
};

const zoom = (...stops) => ['interpolate', ['exponential', 1.4], ['zoom'], ...stops];
const name = ['coalesce', ['get', 'name:en'], ['get', 'name:latin'], ['get', 'name']];
const is = (key, ...values) => ['match', ['get', key], values, true, false];

function style(mode) {
  const c = themes[mode];
  const text = (color, width = 1.2) => ({ 'text-color': color, 'text-halo-color': c.halo, 'text-halo-width': width, 'text-halo-blur': 0.4 });
  const roads = (id, classes, minzoom, color, width) => ({
    id, type: 'line', source: 'base', 'source-layer': 'transportation', minzoom,
    filter: ['all', is('class', ...classes), ['!=', ['get', 'brunnel'], 'tunnel']],
    layout: { 'line-cap': 'round', 'line-join': 'round' },
    paint: { 'line-color': color, 'line-width': width, 'line-opacity': ['interpolate', ['linear'], ['zoom'], minzoom, 0, minzoom + 1, 1] },
  });
  const place = (id, classes, minzoom, maxzoom, size, color, font, extra = {}) => ({
    id, type: 'symbol', source: 'base', 'source-layer': 'place', minzoom, ...(maxzoom ? { maxzoom } : {}),
    filter: ['all', is('class', ...classes), ...(extra.filter ? [extra.filter] : [])],
    layout: {
      'text-field': name, 'text-font': [font], 'text-size': size, 'text-max-width': 8, 'text-padding': 6,
      ...extra.layout,
    },
    paint: text(color),
  });
  const shield = (id, network, sprite, minzoom) => ({
    id, type: 'symbol', source: 'base', 'source-layer': 'transportation_name', minzoom,
    filter: ['all', ['has', 'ref'], ['<=', ['length', ['get', 'ref']], 4], network],
    layout: {
      'symbol-placement': 'point', 'symbol-spacing': 420, 'icon-rotation-alignment': 'viewport', 'text-rotation-alignment': 'viewport',
      'icon-image': ['concat', sprite, '-', ['to-string', ['length', ['get', 'ref']]]],
      'text-field': ['get', 'ref'], 'text-font': ['Inter SemiBold'], 'text-size': 9.5, 'text-offset': [0, 0.06],
      'text-padding': 30, 'icon-padding': 30,
    },
    paint: { 'text-color': c.shieldText, 'icon-opacity': mode === 'dark' ? 0.9 : 0.85 },
  });

  return {
    version: 8,
    name: `Planetime ${mode}`,
    metadata: { 'planetime:theme': mode },
    glyphs: '__BASE__/map/glyphs/{fontstack}/{range}.pbf',
    sprite: '__BASE__/map/sprites/planetime',
    sources: {
      base: { type: 'vector', tiles: ['__TILES_URL__'], minzoom: 0, maxzoom: '__TILES_MAXZOOM__', attribution: '__TILES_ATTRIBUTION__' },
      airports: { type: 'geojson', data: '__BASE__/map/airports.geojson' },
      runways: { type: 'geojson', data: '__BASE__/map/runways.geojson', tolerance: 0 },
    },
    layers: [
      { id: 'land', type: 'background', paint: { 'background-color': c.land } },
      { id: 'landcover', type: 'fill', source: 'base', 'source-layer': 'landcover',
        filter: is('class', 'wood', 'grass', 'sand', 'ice', 'farmland', 'wetland'),
        paint: {
          'fill-color': ['match', ['get', 'class'], ['wood'], c.wood, ['sand'], c.sand, ['ice'], c.ice, c.grass],
          'fill-opacity': ['match', ['get', 'class'], ['wood'], 0.9, ['ice'], 0.6, 0.55], 'fill-antialias': false } },
      { id: 'urban', type: 'fill', source: 'base', 'source-layer': 'landuse',
        filter: is('class', 'residential', 'suburb', 'neighbourhood', 'commercial', 'industrial', 'retail'),
        paint: { 'fill-color': c.urban, 'fill-opacity': ['interpolate', ['linear'], ['zoom'], 4, 0.4, 9, 0.85], 'fill-antialias': false } },
      { id: 'park', type: 'fill', source: 'base', 'source-layer': 'park', paint: { 'fill-color': c.wood, 'fill-opacity': 0.45 } },
      { id: 'water', type: 'fill', source: 'base', 'source-layer': 'water', paint: { 'fill-color': c.water } },
      { id: 'river', type: 'line', source: 'base', 'source-layer': 'waterway', minzoom: 6,
        layout: { 'line-cap': 'round', 'line-join': 'round' },
        paint: { 'line-color': c.river, 'line-width': zoom(6, 0.4, 10, 1.1, 14, 3) } },
      roads('road-minor', ['secondary', 'tertiary', 'minor'], 9, c.roadMinor, zoom(9, 0.5, 12, 1.4, 16, 6)),
      roads('road', ['primary', 'trunk'], 7, c.road, zoom(7, 0.5, 10, 1.2, 12, 2, 16, 8)),
      roads('road-major', ['motorway'], 5, c.roadMajor, zoom(5, 0.5, 8, 1.1, 10, 1.8, 12, 2.6, 16, 10)),
      { id: 'border-region', type: 'line', source: 'base', 'source-layer': 'boundary', minzoom: 3,
        filter: ['all', ['==', ['get', 'admin_level'], 4], ['!=', ['get', 'maritime'], 1]],
        paint: { 'line-color': c.border, 'line-opacity': 0.35, 'line-width': zoom(3, 0.5, 10, 1.2), 'line-dasharray': [3, 2] } },
      { id: 'border-country', type: 'line', source: 'base', 'source-layer': 'boundary',
        filter: ['all', ['==', ['get', 'admin_level'], 2], ['!=', ['get', 'maritime'], 1]],
        layout: { 'line-join': 'round' },
        paint: { 'line-color': c.border, 'line-opacity': 0.6, 'line-width': zoom(1, 0.6, 10, 1.8) } },
      { id: 'runways', type: 'line', source: 'runways', minzoom: 8.5,
        layout: { 'line-cap': 'butt' },
        paint: { 'line-color': c.runway, 'line-opacity': ['interpolate', ['linear'], ['zoom'], 8.5, 0, 9.5, 0.9],
          'line-width': zoom(8.5, 1, 10, 1.6, 12, 3.2, 14, 8, 16, 26) } },
      { id: 'water-name', type: 'symbol', source: 'base', 'source-layer': 'water_name', minzoom: 2,
        layout: { 'text-field': name, 'text-font': ['Inter Regular'], 'text-size': zoom(2, 10, 8, 13), 'text-letter-spacing': 0.08, 'text-max-width': 6 },
        paint: text(c.waterLabel, 0.6) },
      shield('shield-interstate', ['==', ['get', 'network'], 'us-interstate'], 'interstate', 7.5),
      shield('shield-highway', ['all', ['!=', ['get', 'network'], 'us-interstate'], is('class', 'motorway', 'trunk', 'primary')], 'highway', 9),
      place('place-village', ['village', 'hamlet', 'suburb', 'neighbourhood'], 9.5, 0, zoom(9.5, 10.5, 14, 14), c.labelSoft, 'Inter Medium'),
      place('place-town', ['town'], 7.5, 0, zoom(7.5, 10.5, 10, 12.5, 14, 17), c.labelSoft, 'Inter Medium'),
      place('place-city', ['city'], 3.5, 13, zoom(3.5, 10.5, 7, 13, 10, 17, 13, 22), c.label, 'Inter SemiBold'),
      place('place-state', ['state', 'province'], 3.5, 7, zoom(3.5, 9.5, 7, 13), c.labelSoft, 'Inter Medium',
        { layout: { 'text-transform': 'uppercase', 'text-letter-spacing': 0.12 } }),
      place('place-country', ['country'], 1.5, 7, zoom(1.5, 10, 6, 17), c.label, 'Inter SemiBold', { layout: { 'text-letter-spacing': 0.04 } }),
      { id: 'airports', type: 'symbol', source: 'airports', minzoom: 5,
        filter: ['<=', ['get', 'rank'], ['step', ['zoom'], 0, 7, 1, 9, 2]],
        layout: {
          'icon-image': `airport-${mode}`, 'icon-size': zoom(5, 0.75, 10, 1.1), 'icon-allow-overlap': false,
          'text-field': ['coalesce', ['get', 'iata'], ['get', 'icao']], 'text-font': ['Inter SemiBold'], 'text-size': zoom(5, 9.5, 10, 12.5),
          'text-anchor': 'left', 'text-offset': [0.75, 0], 'text-optional': true, 'text-letter-spacing': 0.03 },
        paint: text(c.airport) },
    ],
  };
}

for (const mode of ['dark', 'light']) {
  const s = style(mode);
  fs.writeFileSync(path.join(OUT, `style-${mode}.json`), JSON.stringify(s, null, 1));
  console.log(`style-${mode}: ${s.layers.length} layers`);
}
