@file:OptIn(ExperimentalMaterial3Api::class, ExperimentalMaterial3ExpressiveApi::class)

package expo.modules.planetimesheet

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.gestures.AnchoredDraggableDefaults
import androidx.compose.foundation.gestures.AnchoredDraggableState
import androidx.compose.foundation.gestures.DraggableAnchors
import androidx.compose.foundation.gestures.Orientation
import androidx.compose.foundation.gestures.anchoredDraggable
import androidx.compose.foundation.gestures.animateTo
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBars
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.statusBars
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.BottomSheetDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExperimentalMaterial3ExpressiveApi
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.input.nestedscroll.NestedScrollConnection
import androidx.compose.ui.input.nestedscroll.NestedScrollSource
import androidx.compose.ui.input.nestedscroll.nestedScroll
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.collapse
import androidx.compose.ui.semantics.dismiss
import androidx.compose.ui.semantics.expand
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.Velocity
import androidx.compose.ui.unit.dp
import expo.modules.kotlin.records.Field
import expo.modules.kotlin.records.Record
import expo.modules.kotlin.views.ComposeProps
import expo.modules.kotlin.views.FunctionalComposableScope
import expo.modules.kotlin.views.OptimizedComposeProps
import expo.modules.ui.ModifierList
import expo.modules.ui.UIComposableScope
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.drop
import kotlinx.coroutines.launch
import kotlin.math.roundToInt

@OptimizedComposeProps
data class StandardSheetProps(
  val open: Boolean = false,
  /** Height of the small size in dp, above the navigation bar. */
  val smallHeight: Float = 280f,
  val modifiers: ModifierList = emptyList()
) : ComposeProps

data class DetentEvent(@Field val detent: String) : Record

private enum class Detent { Hidden, Small, Large }

/**
 * A Material 3 standard bottom sheet: no scrim, and everything beside it stays live. Material's own
 * component stops only at half the screen, and its scaffold lays a surface over the map that takes
 * the touches, so this is its anatomy on the same tokens with a small size of our choosing.
 */
@Composable
internal fun FunctionalComposableScope.StandardSheetContent(
  props: StandardSheetProps,
  onDetentChange: (String) -> Unit,
  onCloseRequest: () -> Unit,
  onHidden: () -> Unit
) {
  val density = LocalDensity.current
  val scope = rememberCoroutineScope()
  val spring = MaterialTheme.motionScheme.defaultSpatialSpec<Float>()
  val state = remember { AnchoredDraggableState(Detent.Hidden) }
  val open by rememberUpdatedState(props.open)
  val closeRequest by rememberUpdatedState(onCloseRequest)
  val hidden by rememberUpdatedState(onHidden)
  val detentChange by rememberUpdatedState(onDetentChange)

  // Nothing here listens for touches outside the sheet, so they fall through to the map.
  BoxWithConstraints(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
    val full = constraints.maxHeight.toFloat()
    val navigation = WindowInsets.navigationBars.getBottom(density)
    val top = WindowInsets.statusBars.getTop(density) + with(density) { 8.dp.toPx() }
    val small = (full - with(density) { props.smallHeight.dp.toPx() } - navigation).coerceAtLeast(top)
    val anchors = remember(full, small, top) {
      DraggableAnchors {
        Detent.Hidden at full
        Detent.Small at small
        Detent.Large at top
      }
    }
    SideEffect { state.updateAnchors(anchors, state.targetValue) }

    LaunchedEffect(props.open) {
      if (props.open) {
        if (state.targetValue == Detent.Hidden) state.animateTo(Detent.Small, spring)
      } else {
        state.animateTo(Detent.Hidden, spring)
        // Also when it never came up, closed again before it was first drawn: somebody waits for this.
        hidden()
      }
    }
    LaunchedEffect(state) {
      snapshotFlow { state.settledValue }.distinctUntilChanged().drop(1).collect {
        when (it) {
          Detent.Hidden -> if (open) closeRequest()
          Detent.Small -> detentChange("small")
          Detent.Large -> detentChange("large")
        }
      }
    }

    BackHandler(enabled = props.open) {
      if (state.targetValue == Detent.Large) {
        scope.launch { state.animateTo(Detent.Small, spring) }
      } else {
        closeRequest()
      }
    }

    val fling = AnchoredDraggableDefaults.flingBehavior(state, animationSpec = spring)
    val nested = remember(state) { SheetScroll(state) { state.settle(spring) } }

    if (state.settledValue != Detent.Hidden || props.open) {
      Surface(
        modifier = Modifier
          .widthIn(max = BottomSheetDefaults.SheetMaxWidth)
          .fillMaxWidth()
          .height(with(density) { (full - top).toDp() })
          .offset { IntOffset(0, (if (state.offset.isNaN()) full else state.offset).roundToInt()) }
          .nestedScroll(nested)
          .anchoredDraggable(state, Orientation.Vertical, enabled = props.open, flingBehavior = fling)
          .semantics {
            dismiss { closeRequest(); true }
            if (state.settledValue == Detent.Large) {
              collapse { scope.launch { state.animateTo(Detent.Small, spring) }; true }
            } else {
              expand { scope.launch { state.animateTo(Detent.Large, spring) }; true }
            }
          },
        shape = RoundedCornerShape(topStart = 28.dp, topEnd = 28.dp),
        color = BottomSheetDefaults.ContainerColor,
        shadowElevation = BottomSheetDefaults.Elevation
      ) {
        Column(Modifier.fillMaxSize()) {
          Box(Modifier.fillMaxWidth(), contentAlignment = Alignment.Center) {
            BottomSheetDefaults.DragHandle()
          }
          Box(Modifier.weight(1f).fillMaxWidth()) {
            Children(UIComposableScope(boxScope = this))
          }
        }
      }
    }
  }
}

/**
 * Hands a drag from the content to the sheet and back: up, the sheet grows before the content
 * scrolls; down, the content returns to its top before the sheet shrinks.
 */
private class SheetScroll(
  private val state: AnchoredDraggableState<Detent>,
  private val settle: suspend () -> Unit
) : NestedScrollConnection {
  private fun between() = state.offset > state.anchors.minPosition()

  override fun onPreScroll(available: Offset, source: NestedScrollSource): Offset =
    if (available.y < 0 && source == NestedScrollSource.UserInput) {
      Offset(0f, state.dispatchRawDelta(available.y))
    } else {
      Offset.Zero
    }

  override fun onPostScroll(consumed: Offset, available: Offset, source: NestedScrollSource): Offset =
    if (source == NestedScrollSource.UserInput) {
      Offset(0f, state.dispatchRawDelta(available.y))
    } else {
      Offset.Zero
    }

  override suspend fun onPreFling(available: Velocity): Velocity =
    if (available.y < 0 && between()) {
      settle()
      available
    } else {
      Velocity.Zero
    }

  override suspend fun onPostFling(consumed: Velocity, available: Velocity): Velocity {
    if (between()) settle()
    return if (between()) available else Velocity.Zero
  }
}
