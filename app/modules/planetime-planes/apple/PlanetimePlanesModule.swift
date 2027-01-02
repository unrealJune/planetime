import ExpoModulesCore

public class PlanetimePlanesModule: Module {
  public func definition() -> ModuleDefinition {
    Name("PlanetimePlanes")

    Function("set") { (rows: Float64Array, count: Int, skew: Double) in
      let there = min(count, rows.length / Int(PlaneSky.columns))
      PlaneSky.setRows(rows.rawPointer.assumingMemoryBound(to: Double.self), count: there, skew: skew)
    }

    Function("look") { (sizes: [Double], halo: [Double]) in
      PlaneSky.look(withSizes: sizes.map(NSNumber.init), halo: halo.map(NSNumber.init))
    }

    /// Again for every new style: it takes the layers of the last one with it.
    AsyncFunction("attach") { (below: String) in
      PlaneSky.attachToMap(in: self.appContext?.utilities?.currentViewController()?.view.window, below: below)
    }.runOnQueue(.main)

    AsyncFunction("detach") {
      PlaneSky.detach()
    }.runOnQueue(.main)
  }
}
