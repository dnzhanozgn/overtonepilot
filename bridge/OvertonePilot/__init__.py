"""Overtone Pilot köprüsü: Live'ın API'sinde olup AbletonMCP'nin sunmadığı Arrangement ve warp işlemleri.

Yalnız bu bilgisayardan ve anahtarla erişilir. AbletonMCP kendi satırında çalışmıyorsa onu da başlatır.
"""
from .core import Bridge
from .tenant import Tenant, port_free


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

            def start_mcp():
                from . import ableton_mcp
                return ableton_mcp.create_instance(c)

            def mcp_free():
                from . import ableton_mcp
                return port_free(ableton_mcp.HOST, ableton_mcp.DEFAULT_PORT)

            self._tenant = Tenant(start_mcp, mcp_free, self.log_message)
            try:
                self._bridge.start()
                self.show_message("Overtone Pilot: hazır")
            except Exception as e:
                self.log_message("Overtone Pilot: " + str(e))
                self.show_message("Overtone Pilot: başlatılamadı")
            try:
                self._timer = Live.Base.Timer(callback=self._tick, interval=20, repeat=True)
                self._timer.start()
            except Exception:
                self._timer = None  # update_display 100 ms'de bir aynı işi görür

        def _tick(self):
            self._bridge.tick()
            self._tenant.tick()

        def update_display(self):
            super(OvertonePilot, self).update_display()
            if getattr(self, "_tenant", None) is not None:
                self._tick()
                self._tenant.update()

        def disconnect(self):
            if self._timer is not None:
                try:
                    self._timer.stop()
                except Exception:
                    pass
            self._tenant.stop()
            self._bridge.stop()
            super(OvertonePilot, self).disconnect()

    return OvertonePilot(c_instance)
