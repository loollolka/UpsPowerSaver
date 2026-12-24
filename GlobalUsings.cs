// WPF projects do not import System.IO by themselves (its Path clashes with the one in System.Windows.Shapes).
global using System.IO;
global using Path = System.IO.Path;
