import { Box, Icon, RNHostView, Surface } from '@expo/ui/jetpack-compose';
import { size } from '@expo/ui/jetpack-compose/modifiers';
import { Image } from 'expo-image';
import { useEffect, useState } from 'react';

import type { Airline, Shape as Kind } from '@/core/api';
import { useClient } from '@/data/session';
import { round } from '@/ui/round';
import { symbols } from '@/ui/symbols';
import { useColors } from '@/ui/theme';

const SIZE = 44;

/** The airline's tail mark, or an aircraft when there is no airline to show. */
export function Logo({ airline }: { airline: Airline | null; shape: Kind }) {
  const client = useClient();
  const colors = useColors();
  const url = airline?.logoUrl ? client.url(airline.logoUrl) : null;
  const [headers, setHeaders] = useState<Record<string, string> | null>(null);
  const [failed, setFailed] = useState<string | null>(null);
  useEffect(() => {
    let live = true;
    client.headers().then(
      (h) => live && setHeaders(h),
      () => {}
    );
    return () => {
      live = false;
    };
  }, [client, url]);

  if (url && headers && failed !== url) {
    return (
      <RNHostView matchContents>
        <Image
          source={{ uri: url, headers }}
          style={{ width: SIZE, height: SIZE, borderRadius: 12 }}
          contentFit="contain"
          transition={150}
          onError={() => setFailed(url)}
          accessible={false}
        />
      </RNHostView>
    );
  }
  return (
    <Surface
      color={colors.secondaryContainer}
      contentColor={colors.onSecondaryContainer}
      shape={round(SIZE)}
      modifiers={[size(SIZE, SIZE)]}
    >
      <Box contentAlignment="center" modifiers={[size(SIZE, SIZE)]}>
        <Icon source={symbols.flight} size={24} />
      </Box>
    </Surface>
  );
}
