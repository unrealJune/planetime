import { Image as Glyph, RNHostView } from '@expo/ui/swift-ui';
import { background, font, foregroundStyle, frame, shapes } from '@expo/ui/swift-ui/modifiers';
import { Image } from 'expo-image';
import { useEffect, useState } from 'react';

import type { Airline, Shape } from '@/core/api';
import { useClient } from '@/data/session';

const SIZE = 40;

/** The airline's tail mark, or the kind of aircraft when there is no airline to show. */
export function Logo({ airline, shape }: { airline: Airline | null; shape: Shape }) {
  const client = useClient();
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
          style={{ width: SIZE, height: SIZE, borderRadius: 9, borderCurve: 'continuous' }}
          contentFit="contain"
          transition={150}
          onError={() => setFailed(url)}
          accessible={false}
        />
      </RNHostView>
    );
  }
  return (
    <Glyph
      systemName={
        shape === 'helicopter' ? 'fan.fill' : shape === 'vehicle' ? 'truck.box.fill' : 'airplane'
      }
      modifiers={[
        font({ size: 19, weight: 'semibold' }),
        foregroundStyle({ type: 'hierarchical', style: 'secondary' }),
        frame({ width: SIZE, height: SIZE }),
        background({ type: 'hierarchical', style: 'quinary' }, shapes.circle()),
      ]}
    />
  );
}
