#import "PlaneSky.h"

#import <MapLibre/MapLibre.h>
#import <MetalKit/MetalKit.h>

#include "shared/planes.hpp"

using planetime::Instance;

namespace {

/// One sky for the app, whatever happens to the map.
planetime::Planes sky;

NSString *const LAYER = @"planes";

struct Uniforms {
  simd_float4 halo;
  float haloWidth, reach, cells, unused;
};

NSString *const SHADERS = @R"(
#include <metal_stdlib>
using namespace metal;

struct Plane { packed_float4 place; packed_float3 pose; uchar4 color; };
struct Uniforms { float4 halo; float haloWidth, reach, cells, unused; };
struct Dot { float4 position [[position]]; float2 at; float4 tint; };

vertex Dot plane_vertex(uint corner_ [[vertex_id]], uint which [[instance_id]],
                        constant Plane *planes [[buffer(0)]], constant Uniforms &all [[buffer(1)]]) {
  Plane plane = planes[which];
  float2 corner = float2(corner_ & 1, corner_ >> 1) * 2.0 - 1.0;
  float sine = plane.pose[0], cosine = plane.pose[1], cell = plane.pose[2];
  float2 turned = float2(corner.x * cosine + corner.y * sine, corner.y * cosine - corner.x * sine);
  Dot out;
  out.position = float4(plane.place[0] + turned.x * plane.place[2], plane.place[1] + turned.y * plane.place[3], 0.0, 1.0);
  out.at = float2(corner.x * 0.5 + 0.5, (cell + 0.5 - corner.y * 0.5) / all.cells);
  out.tint = float4(plane.color) / 255.0;
  return out;
}

fragment float4 plane_fragment(Dot in [[stage_in]], texture2d<float> silhouettes [[texture(0)]], constant Uniforms &all [[buffer(1)]]) {
  constexpr sampler smooth(filter::linear, address::clamp_to_edge);
  float away = (0.5 - silhouettes.sample(smooth, in.at).r) * 2.0 * all.reach;
  float soft = max(fwidth(away), 0.0001) * 0.7;
  float body = 1.0 - smoothstep(-soft, soft, away);
  float around = (1.0 - smoothstep(-soft, soft, away - all.haloWidth)) * all.halo.a;
  return mix(float4(all.halo.rgb, 1.0) * around, float4(in.tint.rgb, 1.0), body) * in.tint.a;
}
)";

/// The chip may still be reading what it was given for the last frames.
constexpr NSUInteger BUFFERS = 4;

}  // namespace

@interface PlaneLayer : MLNCustomStyleLayer
@end

@implementation PlaneLayer {
  id<MTLRenderPipelineState> _pipeline;
  id<MTLDepthStencilState> _flat;
  id<MTLTexture> _silhouettes;
  id<MTLBuffer> _buffers[BUFFERS];
  NSUInteger _turn;
  std::vector<Instance> _instances;
}

/// Made for the very surface the map draws on, whose formats are known only now.
- (void)prepareFor:(MTLRenderPassDescriptor *)pass device:(id<MTLDevice>)device {
  NSError *error = nil;
  id<MTLLibrary> library = [device newLibraryWithSource:SHADERS options:nil error:&error];
  MTLRenderPipelineDescriptor *what = [MTLRenderPipelineDescriptor new];
  what.vertexFunction = [library newFunctionWithName:@"plane_vertex"];
  what.fragmentFunction = [library newFunctionWithName:@"plane_fragment"];
  what.rasterSampleCount = pass.colorAttachments[0].texture.sampleCount;
  what.depthAttachmentPixelFormat = pass.depthAttachment.texture ? pass.depthAttachment.texture.pixelFormat : MTLPixelFormatInvalid;
  what.stencilAttachmentPixelFormat = pass.stencilAttachment.texture ? pass.stencilAttachment.texture.pixelFormat : MTLPixelFormatInvalid;
  MTLRenderPipelineColorAttachmentDescriptor *color = what.colorAttachments[0];
  color.pixelFormat = pass.colorAttachments[0].texture.pixelFormat;
  color.blendingEnabled = YES;
  color.sourceRGBBlendFactor = color.sourceAlphaBlendFactor = MTLBlendFactorOne;
  color.destinationRGBBlendFactor = color.destinationAlphaBlendFactor = MTLBlendFactorOneMinusSourceAlpha;
  if (library) _pipeline = [device newRenderPipelineStateWithDescriptor:what error:&error];
  if (!_pipeline) NSLog(@"PlanetimePlanes: %@", error);

  MTLDepthStencilDescriptor *flat = [MTLDepthStencilDescriptor new];
  flat.depthCompareFunction = MTLCompareFunctionAlways;
  flat.depthWriteEnabled = NO;
  _flat = [device newDepthStencilStateWithDescriptor:flat];

  using namespace planetime;
  MTLTextureDescriptor *cells = [MTLTextureDescriptor texture2DDescriptorWithPixelFormat:MTLPixelFormatR8Unorm width:atlas::CELL height:atlas::CELL * atlas::COUNT mipmapped:NO];
  _silhouettes = [device newTextureWithDescriptor:cells];
  const auto pixels = silhouettes();
  [_silhouettes replaceRegion:MTLRegionMake2D(0, 0, atlas::CELL, atlas::CELL * atlas::COUNT) mipmapLevel:0 withBytes:pixels.data() bytesPerRow:atlas::CELL];
}

- (void)drawInMapView:(MLNMapView *)mapView withContext:(MLNStyleLayerDrawingContext)at {
  id<MTLRenderCommandEncoder> encoder = self.renderEncoder;
  if (!encoder) return;
  if (!_silhouettes) [self prepareFor:self.renderPassDesc device:encoder.device];
  if (!_pipeline) return;

  const MLNMatrix4 &m = at.projectionMatrix;
  const double matrix[] = {m.m00, m.m01, m.m02, m.m03, m.m10, m.m11, m.m12, m.m13, m.m20, m.m21, m.m22, m.m23, m.m30, m.m31, m.m32, m.m33};
  sky.frame({at.size.width, at.size.height, at.centerCoordinate.longitude, at.zoomLevel, at.direction, matrix}, _instances);
  if (_instances.empty()) return;

  const NSUInteger bytes = _instances.size() * sizeof(Instance);
  _turn = (_turn + 1) % BUFFERS;
  if (_buffers[_turn].length < bytes) _buffers[_turn] = [encoder.device newBufferWithLength:bytes * 3 / 2 options:MTLResourceStorageModeShared];
  memcpy(_buffers[_turn].contents, _instances.data(), bytes);

  const auto halo = sky.halo();
  const Uniforms all = {simd_make_float4(halo.red, halo.green, halo.blue, halo.alpha), halo.width, planetime::atlas::REACH, planetime::atlas::COUNT, 0};
  [encoder setRenderPipelineState:_pipeline];
  [encoder setDepthStencilState:_flat];
  [encoder setCullMode:MTLCullModeNone];
  [encoder setVertexBuffer:_buffers[_turn] offset:0 atIndex:0];
  [encoder setVertexBytes:&all length:sizeof(all) atIndex:1];
  [encoder setFragmentBytes:&all length:sizeof(all) atIndex:1];
  [encoder setFragmentTexture:_silhouettes atIndex:0];
  [encoder drawPrimitives:MTLPrimitiveTypeTriangleStrip vertexStart:0 vertexCount:4 instanceCount:_instances.size()];
}

@end

@implementation PlaneSky

static __weak MLNMapView *map;
/// Goes up when whoever is waiting should stop.
static NSUInteger flight, search;

+ (NSInteger)columns {
  return planetime::Planes::COLUMNS;
}

+ (void)setRows:(const double *)rows count:(NSInteger)count skew:(double)skew {
  sky.set(rows, static_cast<size_t>(MAX(count, 0)), skew);
  dispatch_async(dispatch_get_main_queue(), ^{ [self fly]; });
}

+ (void)lookWithSizes:(NSArray<NSNumber *> *)sizes halo:(NSArray<NSNumber *> *)halo {
  std::vector<double> stops;
  for (NSNumber *each in sizes) stops.push_back(each.doubleValue);
  float ring[5] = {};
  for (NSUInteger i = 0; i < MIN(halo.count, 5u); i++) ring[i] = halo[i].floatValue;
  sky.look(stops.data(), stops.size(), {ring[0], ring[1], ring[2], ring[3], ring[4]});
  dispatch_async(dispatch_get_main_queue(), ^{ [self fly]; });
}

/// They fly between updates, too. The map draws itself only when somebody asks.
+ (void)fly {
  const NSUInteger mine = ++flight;
  if (!map) return;
  if (UIApplication.sharedApplication.applicationState != UIApplicationStateBackground) [map triggerRepaint];
  dispatch_after(dispatch_time(DISPATCH_TIME_NOW, static_cast<int64_t>(sky.wait() * NSEC_PER_MSEC)), dispatch_get_main_queue(), ^{
    if (mine == flight) [self fly];
  });
}

+ (void)attachToMapIn:(UIView *)view below:(NSString *)layer {
  MLNMapView *found = [self mapIn:view];
  if (!found) return;
  map = found;
  [self putBelow:layer search:++search tries:100];
}

/// The other layers are added one by one, and the order they are drawn in is the order they came in.
+ (void)putBelow:(NSString *)below search:(NSUInteger)mine tries:(NSInteger)tries {
  MLNStyle *style = map.style;
  if (mine != search || !map || [style layerWithIdentifier:LAYER]) return;
  MLNStyleLayer *above = [style layerWithIdentifier:below];
  if (!above && tries > 0) {
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 50 * NSEC_PER_MSEC), dispatch_get_main_queue(), ^{
      [self putBelow:below search:mine tries:tries - 1];
    });
    return;
  }
  PlaneLayer *planes = [[PlaneLayer alloc] initWithIdentifier:LAYER];
  if (above) [style insertLayer:planes belowLayer:above];
  else [style addLayer:planes];
  [self fly];
}

+ (void)detach {
  map = nil;
  flight++;
  search++;
}

+ (MLNMapView *)mapIn:(UIView *)view {
  if ([view isKindOfClass:MLNMapView.class]) return (MLNMapView *)view;
  for (UIView *each in view.subviews)
    if (MLNMapView *found = [self mapIn:each]) return found;
  return nil;
}

@end
