"""AbletonMCP'yi Pilot'un satırında çalıştırır; Live'da tek Control Surface seçmek yeter.

AbletonMCP'nin dosyası (ableton_mcp.py) olduğu gibi durur. Kullanıcı onu kendi satırında zaten çalıştırıyorsa
kapısı doludur; o zaman burada ikincisi açılmaz.
"""
import socket
import time


def port_free(host, port):
    s = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    try:
        s.bind((host, port))
        return True
    except OSError:
        return False
    finally:
        s.close()


class Tenant(object):
    # Live satırları sırayla başlatır; kullanıcının kendi AbletonMCP'si önce açılabilsin diye biraz beklenir.
    WAIT, AGAIN = 1.5, 5.0

    def __init__(self, make, free, log, clock=time.time):
        self._make, self._free, self._log, self._clock = make, free, log, clock
        self._next = clock() + self.WAIT
        self._off = False
        self.surface = None

    def tick(self):
        if self._off or self.surface is not None or self._clock() < self._next:
            return
        self._next = self._clock() + self.AGAIN
        try:
            if not self._free():
                return
            made = self._make()
        except Exception as e:
            # Pilot köprüsü bundan etkilenmeden çalışmayı sürdürür.
            self._off = True
            self._log("Overtone Pilot: AbletonMCP başlatılamadı: %r" % (e,))
            return
        if getattr(made, "running", True):
            self.surface = made
        else:
            self._drop(made)

    def update(self):
        if self.surface is not None:
            self.surface.update_display()

    def stop(self):
        self._off = True
        made, self.surface = self.surface, None
        if made is not None:
            self._drop(made)

    def _drop(self, made):
        try:
            made.disconnect()
        except Exception as e:
            self._log("Overtone Pilot: %r" % (e,))
