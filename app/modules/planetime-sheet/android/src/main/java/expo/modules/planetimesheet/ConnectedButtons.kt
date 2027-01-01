@file:OptIn(ExperimentalMaterial3ExpressiveApi::class)

package expo.modules.planetimesheet

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.material3.ButtonGroupDefaults
import androidx.compose.material3.ExperimentalMaterial3ExpressiveApi
import androidx.compose.material3.Text
import androidx.compose.material3.ToggleButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import expo.modules.kotlin.records.Field
import expo.modules.kotlin.records.Record
import expo.modules.kotlin.views.ComposeProps
import expo.modules.kotlin.views.FunctionalComposableScope
import expo.modules.kotlin.views.OptimizedComposeProps
import expo.modules.ui.ModifierList

@OptimizedComposeProps
data class ConnectedButtonsProps(
  val labels: List<String> = emptyList(),
  val selected: Int = 0,
  val modifiers: ModifierList = emptyList()
) : ComposeProps

data class SelectEvent(@Field val index: Int) : Record

/** Material 3 Expressive's connected button group, which took the place of segmented buttons. */
@Composable
internal fun FunctionalComposableScope.ConnectedButtonsContent(
  props: ConnectedButtonsProps,
  onSelect: (Int) -> Unit
) {
  Row(
    Modifier.fillMaxWidth().selectableGroup(),
    horizontalArrangement = Arrangement.spacedBy(ButtonGroupDefaults.ConnectedSpaceBetween)
  ) {
    props.labels.forEachIndexed { index, label ->
      ToggleButton(
        checked = index == props.selected,
        onCheckedChange = { onSelect(index) },
        modifier = Modifier.weight(1f).semantics { role = Role.RadioButton },
        shapes = when (index) {
          0 -> ButtonGroupDefaults.connectedLeadingButtonShapes()
          props.labels.lastIndex -> ButtonGroupDefaults.connectedTrailingButtonShapes()
          else -> ButtonGroupDefaults.connectedMiddleButtonShapes()
        }
      ) {
        Text(label, maxLines = 1, overflow = TextOverflow.Ellipsis)
      }
    }
  }
}
