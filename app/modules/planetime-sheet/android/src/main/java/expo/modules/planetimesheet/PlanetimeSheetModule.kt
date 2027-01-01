package expo.modules.planetimesheet

import expo.modules.kotlin.modules.Module
import expo.modules.kotlin.modules.ModuleDefinition
import expo.modules.ui.ExpoUIView

class PlanetimeSheetModule : Module() {
  override fun definition() = ModuleDefinition {
    Name("PlanetimeSheet")

    ExpoUIView<StandardSheetProps>("StandardSheetView") {
      val onDetentChange by Event<DetentEvent>()
      val onCloseRequest by Event<Unit>()
      val onHidden by Event<Unit>()

      Content { props ->
        StandardSheetContent(
          props,
          onDetentChange = { onDetentChange(DetentEvent(it)) },
          onCloseRequest = { onCloseRequest(Unit) },
          onHidden = { onHidden(Unit) }
        )
      }
    }

    ExpoUIView<ConnectedButtonsProps>("ConnectedButtonsView") {
      val onChoose by Event<SelectEvent>()

      Content { props ->
        ConnectedButtonsContent(props, onSelect = { onChoose(SelectEvent(it)) })
      }
    }
  }
}
