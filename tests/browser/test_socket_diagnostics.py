import errno
import unittest
from unittest.mock import patch

import run_smoke


class SpotifyPortDiagnosticsTests(unittest.TestCase):
    def test_address_in_use_and_permission_errors_are_distinguished(self):
        for code, message in (
            (errno.EADDRINUSE, "already in use"),
            (errno.EACCES, "Permission denied"),
            (errno.EPERM, "Permission denied"),
        ):
            with self.subTest(errno=code), patch.object(run_smoke.socket, "socket") as factory:
                error = OSError(code, "socket error")
                factory.return_value.__enter__.return_value.bind.side_effect = error
                with self.assertRaisesRegex(RuntimeError, message) as raised:
                    run_smoke.verify_spotify_browser_authorization({}, None)
                self.assertIs(raised.exception.__cause__, error)

    def test_unexpected_socket_error_is_not_misreported(self):
        with patch.object(run_smoke.socket, "socket") as factory:
            error = OSError(errno.ENETDOWN, "network unavailable")
            factory.return_value.__enter__.return_value.bind.side_effect = error
            with self.assertRaises(OSError) as raised:
                run_smoke.verify_spotify_browser_authorization({}, None)
            self.assertIs(raised.exception, error)


if __name__ == "__main__":
    unittest.main()
