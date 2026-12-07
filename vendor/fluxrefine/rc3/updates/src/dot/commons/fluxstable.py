"""Bounded hold of confirmed transformed preview frames, never raw inputs."""
class PreviewHold:
    def __init__(self, seconds=1.5):
        self.seconds = seconds
        self.clear()

    def clear(self):
        self.frame = self.session = self.sequence = self.captured = self.when = None

    def remember(self, frame, token, now, transformed):
        if not transformed or token is None:
            self.clear()
            return
        self.frame = frame.copy()
        self.session = tuple(token[:2])
        self.sequence, self.captured = token[2:4]
        self.when = now

    def select(self, fallback, token, now):
        if (self.frame is not None and token is not None
                and self.session == tuple(token[:2])
                and self.frame.shape == fallback.shape
                and self.frame.dtype == fallback.dtype
                and 0 <= now-self.when < self.seconds):
            return self.frame, self.sequence, self.captured, True
        self.clear()
        return fallback, token[2], token[3], False
