import ExpoModulesCore
import ExpoUI
import SwiftUI

/// Expo UI's `searchable` has no way to start with the keyboard up, which is what tapping a search
/// bar should do. This one does.
public class PlanetimeSearchModule: Module {
  public func definition() -> ModuleDefinition {
    Name("PlanetimeSearch")

    // Never unregistered: on a reload the new module is created before the old one is destroyed, so
    // the old one would take away what the new one had just added.
    OnCreate {
      ViewModifierRegistry.register("activeSearch") { params, _, send in
        ActiveSearch(prompt: params["prompt"] as? String ?? "", send: send)
      }
    }
  }
}

internal struct ActiveSearch: ViewModifier {
  let prompt: String
  let send: EventDispatcher
  @State private var text = ""
  @State private var active = true

  func body(content: Content) -> some View {
    field(content)
      .onChange(of: text) { text in
        send(["activeSearch": ["text": text]])
      }
  }

  @ViewBuilder
  private func field(_ content: Content) -> some View {
    let place = SearchFieldPlacement.navigationBarDrawer(displayMode: .always)
    if #available(iOS 17.0, *) {
      content.searchable(text: $text, isPresented: $active, placement: place, prompt: Text(prompt))
    } else {
      content.searchable(text: $text, placement: place, prompt: Text(prompt))
    }
  }
}
