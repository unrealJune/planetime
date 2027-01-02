package expo.modules.planetimeplanes

import android.os.Handler
import android.os.Looper
import android.view.View
import android.view.ViewGroup
import expo.modules.kotlin.functions.Queues
import expo.modules.kotlin.modules.Module
import expo.modules.kotlin.modules.ModuleDefinition
import expo.modules.kotlin.typedarray.Float64Array
import java.nio.ByteBuffer
import org.maplibre.android.maps.MapLibreMap
import org.maplibre.android.maps.MapView
import org.maplibre.android.maps.Style
import org.maplibre.android.style.layers.CustomLayer

/** The aircraft, and the layer that draws them. See cpp/planes.cpp. */
internal object Sky {
  init {
    System.loadLibrary("planetimeplanes")
  }

  external fun layer(): Long
  external fun set(rows: ByteBuffer, count: Int, skew: Double)
  external fun look(sizes: DoubleArray, halo: DoubleArray)
  external fun pause(): Double
}

private const val LAYER = "planes"
private const val TRIES = 100
private const val TRY_MS = 50L

class PlanetimePlanesModule : Module() {
  private val main = Handler(Looper.getMainLooper())
  private var map: MapLibreMap? = null
  private var awake = true

  /** They fly between updates, too. The map draws itself only when somebody asks. */
  private val fly = object : Runnable {
    override fun run() {
      main.removeCallbacks(this)
      val map = map ?: return
      if (!awake) return
      map.triggerRepaint()
      main.postDelayed(this, Sky.pause().toLong())
    }
  }

  override fun definition() = ModuleDefinition {
    Name("PlanetimePlanes")

    Function("set") { rows: Float64Array, count: Int, skew: Double ->
      Sky.set(rows.toDirectBuffer(), count, skew)
      main.post(fly)
      Unit
    }

    Function("look") { sizes: DoubleArray, halo: DoubleArray ->
      Sky.look(sizes, halo)
      main.post(fly)
      Unit
    }

    /** Puts them on the map that is on the screen, below a layer of the style. Again for every new style. */
    AsyncFunction("attach") { below: String ->
      appContext.currentActivity?.window?.decorView?.let(::mapIn)?.getMapAsync { found ->
        map = found
        found.getStyle { style -> put(style, below, TRIES) }
      }
      Unit
    }.runOnQueue(Queues.MAIN)

    AsyncFunction("detach") {
      map = null
      main.removeCallbacksAndMessages(null)
    }.runOnQueue(Queues.MAIN)

    OnActivityEntersForeground {
      awake = true
      main.post(fly)
    }
    OnActivityEntersBackground { awake = false }
  }

  /** The other layers are added one by one, and the order they are drawn in is the order they came in. */
  private fun put(style: Style, below: String, tries: Int) {
    if (!style.isFullyLoaded || style.getLayer(LAYER) != null) return
    if (style.getLayer(below) == null && tries > 0) {
      main.postDelayed({ put(style, below, tries - 1) }, TRY_MS)
      return
    }
    val layer = CustomLayer(LAYER, Sky.layer())
    if (style.getLayer(below) != null) style.addLayerBelow(layer, below) else style.addLayer(layer)
    main.post(fly)
  }

  private fun mapIn(view: View): MapView? = when (view) {
    is MapView -> view
    is ViewGroup -> (0 until view.childCount).firstNotNullOfOrNull { mapIn(view.getChildAt(it)) }
    else -> null
  }
}
