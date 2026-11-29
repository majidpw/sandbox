"""ModelConverter entry point: no arguments opens the GUI, arguments run the CLI (see convert.py)."""
import sys, pathlib
sys.path.insert(0, str(pathlib.Path(getattr(sys, '_MEIPASS', pathlib.Path(__file__).resolve().parent))))

if __name__ == '__main__':
    if len(sys.argv) > 1:
        import convert
        sys.exit(convert.main())
    import desktop
    desktop.main()
