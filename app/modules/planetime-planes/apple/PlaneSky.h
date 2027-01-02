#import <UIKit/UIKit.h>

NS_ASSUME_NONNULL_BEGIN

/// The aircraft, and the layer of the map that draws them.
@interface PlaneSky : NSObject

/// How many numbers there are for each aircraft.
@property (class, nonatomic, readonly) NSInteger columns;

/// From any thread. `rows` is only read during the call.
+ (void)setRows:(const double *)rows count:(NSInteger)count skew:(double)skew;
+ (void)lookWithSizes:(NSArray<NSNumber *> *)sizes halo:(NSArray<NSNumber *> *)halo;

/// On the main thread. Puts the layer on the map in this view, below another one.
+ (void)attachToMapIn:(nullable UIView *)view below:(NSString *)layer;
+ (void)detach;

@end

NS_ASSUME_NONNULL_END
