"""Overtone Pilot köprüsü: Live'ın API'sinde olup AbletonMCP'nin sunmadığı Arrangement ve warp işlemleri.

AbletonMCP'nin yanında, ayrı bir Control Surface olarak çalışır. Yalnız bu bilgisayardan ve anahtarla erişilir.
"""
from .core import Bridge


def create_instance(c_instance):
    import Live
    from _Framework.ControlSurface import ControlSurface

    class OvertonePilot(ControlSurface):
        def __init__(self, c):
            super(OvertonePilot, self).__init__(c)
            app = Live.Application.get_application()
            version = "%d.%d.%d" % (app.get_major_version(), app.get_minor_version(), app.get_bugfix_version())
            self._bridge = Bridge(self.song, Live, version, self.log_message)
            self._timer = None
            try:
                self._bridge.start()
                self.show_message("Overtone Pilot: hazır")
            except Exception as e:
                self.log_message("Overtone Pilot: " + str(e))
                self.show_message("Overtone Pilot: başlatılamadı")
            try:
                self._timer = Live.Base.Timer(callback=self._bridge.tick, interval=20, repeat=True)
                self._timer.start()
            except Exception:
                self._timer = None  # update_display 100 ms'de bir aynı işi görür

        def update_display(self):
            super(OvertonePilot, self).update_display()
            bridge = getattr(self, "_bridge", None)
            if bridge is not None:
                bridge.tick()

        def disconnect(self):
            if self._timer is not None:
                try:
                    self._timer.stop()
                except Exception:
                    pass
            self._bridge.stop()
            super(OvertonePilot, self).disconnect()

    return OvertonePilot(c_instance)
