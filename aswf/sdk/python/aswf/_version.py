"""ASWF structure signatures for an explicit file version."""


def magic(name, major):
    return (name + str(major)).encode("ascii")
