// В WPF-проектах System.IO не подключается автоматически (конфликт имён Path с System.Windows.Shapes).
global using System.IO;
global using Path = System.IO.Path;
