"""Step detection and ETA for the AI creator status window (no GUI code, unit-tested)."""
# Phases in run order; defaults (seconds) are used until real runs have been timed on this PC.
PHASES = [('scan', 'Scan VaM parts', 15), ('ai', 'AI designs the character', 90), ('export', 'VaM exports the character', 75),
          ('fit', 'Fit face and body to the picture', 120), ('convert', 'Convert to Quest GLB', 40)]
KEYWORDS = [('convert', ('reading ', 'normalizing', 'skin weights', 'fitting and weighting', 'expression morph', 'materials and textures',
                         'writing glb', 'validating', 'rendering previews', 'done')),
            ('fit', ('face fitting', 'body fitting', 'vision ai round', 'no realistic face', 'body changed')),
            ('export', ('starting vam', 'vam worker', 'vam export', 'installed questsandbox', 'removed outdated', 'updated ')),
            ('ai', ('asking the', 'ai catalog', 'sending the description', 'ai plan', 'wrote vam preset', 'retrying', 'not valid json')),
            ('scan', ('scanning', 'found '))]


def classify(message):
    m = message.lower()
    for phase, words in KEYWORDS:
        if any(w in m for w in words):
            return phase
    return None


def remaining(expected, order, phase, elapsed_in_phase):
    """Seconds left: rest of the current phase (at least 5 s) plus the expected later phases."""
    if phase not in order:
        return float(sum(expected[k] for k in order))
    i = order.index(phase)
    return max(expected[phase] - elapsed_in_phase, 5.0) + sum(expected[k] for k in order[i + 1:])
