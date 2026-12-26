// Production environment validation.
// Values are read at module load so a production build fails fast when a
// required URL is missing or insecure. Development keeps localhost fallbacks.

const isProduction = process.env.NODE_ENV === 'production';

function assertProductionUrl(name: string, value: string | undefined, expectedProtocol: string): string {
  if (!value) {
    if (isProduction) {
      throw new Error(`Missing required production environment variable: ${name}`);
    }
    return '';
  }
  let url: URL;
  try {
    url = new URL(value);
  } catch {
    throw new Error(`Invalid URL for environment variable ${name}: ${value}`);
  }
  if (isProduction) {
    if (url.protocol !== expectedProtocol + ':') {
      throw new Error(`${name} must use ${expectedProtocol}: in production, got ${url.protocol}`);
    }
    if (url.hostname === 'localhost' || url.hostname === '127.0.0.1') {
      throw new Error(`${name} must not point to localhost in production`);
    }
  }
  return value;
}

export const API_BASE = (() => {
  const url = process.env.REACT_APP_API_URL;
  if (isProduction) {
    const resolved = assertProductionUrl('REACT_APP_API_URL', url, 'https');
    return resolved.endsWith('/') ? resolved : resolved + '/';
  }
  return url || 'http://localhost:5086/api';
})();

export const WS_BASE = (() => {
  const url = process.env.REACT_APP_WS_URL;
  if (isProduction) {
    return assertProductionUrl('REACT_APP_WS_URL', url, 'wss');
  }
  return url || 'ws://localhost:5086';
})();
