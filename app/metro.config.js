const http = require('node:http');

const { getDefaultConfig } = require('expo/metro-config');

const config = getDefaultConfig(__dirname);

// The web app talks to the server that serves it. While developing, Metro serves it instead, so Metro
// passes the server's own paths on. The Host header stays as it was: the server puts it in its answers.
const SERVER = new URL(process.env.PLANETIME_SERVER || 'http://localhost:5240');
const ITS_PATHS = /^\/(api|map|healthz|readyz)(\/|$|\?)/;

config.server.enhanceMiddleware = (metro) => (request, response, next) => {
  if (!ITS_PATHS.test(request.url)) return metro(request, response, next);
  const onward = http.request(
    {
      hostname: SERVER.hostname,
      port: SERVER.port || 80,
      path: request.url,
      method: request.method,
      headers: request.headers,
    },
    (answer) => {
      response.writeHead(answer.statusCode, answer.headers);
      answer.pipe(response);
    }
  );
  onward.on('error', () => {
    response.writeHead(502, { 'Content-Type': 'application/problem+json' });
    response.end(JSON.stringify({ title: `No Planetime server at ${SERVER.origin}.` }));
  });
  request.pipe(onward);
};

module.exports = config;
