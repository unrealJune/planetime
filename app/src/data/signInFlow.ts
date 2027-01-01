import * as AuthSession from 'expo-auth-session';
import * as SecureStore from 'expo-secure-store';

/** What the sign-in page handed back: good for one exchange into tokens. */
export interface Grant {
  code: string;
  codeVerifier: string;
  redirectUri: string;
  issuer: string;
  clientId: string;
  startedAt: number;
}

export interface Ask {
  issuer: string;
  clientId: string;
  scopes: string[];
  discovery: AuthSession.DiscoveryDocument;
}

/** Where the session is kept: the Keychain or Keystore here, and the browser's storage on the web. */
export const vault = {
  get: (key: string) => SecureStore.getItemAsync(key).catch(() => null),
  set: (key: string, value: string) =>
    SecureStore.setItemAsync(key, value, {
      keychainAccessible: SecureStore.AFTER_FIRST_UNLOCK_THIS_DEVICE_ONLY,
    }),
  remove: (key: string) => SecureStore.deleteItemAsync(key),
};

/** Opens the system's own sign-in browser. Null when the person closed it. */
export async function askForCode({
  issuer,
  clientId,
  scopes,
  discovery,
}: Ask): Promise<Grant | null> {
  const startedAt = Date.now();
  const redirectUri = AuthSession.makeRedirectUri({ scheme: 'planetime', path: 'signed-in' });
  const request = new AuthSession.AuthRequest({
    clientId,
    scopes,
    redirectUri,
    usePKCE: true,
    responseType: AuthSession.ResponseType.Code,
  });
  const result = await request.promptAsync(discovery);
  if (result.type === 'cancel' || result.type === 'dismiss') return null;
  if (result.type !== 'success') {
    throw new Error(
      result.type === 'error' && result.error?.description
        ? result.error.description
        : 'Sign-in did not finish.'
    );
  }
  return {
    code: result.params.code!,
    codeVerifier: request.codeVerifier!,
    redirectUri,
    issuer,
    clientId,
    startedAt,
  };
}

/** A sign-in that left this page and came back to it. Only happens on the web. */
export const returned = async (): Promise<Grant | null> => null;

/** One refresh at a time between browser tabs. An app has only the one. */
export const exclusively = <T>(run: () => Promise<T>): Promise<T> => run();
