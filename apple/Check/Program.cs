using FinanceTracker.Apple;

// <questions> <folder with statements> <empty folder> : one answer for each line.
foreach (var line in File.ReadLines(args[0]).Where(l => l.Trim() != ""))
    Console.WriteLine(Bridge.Handle(line.Replace("$FILES", Path.GetFullPath(args[1])).Replace("$DATA", Path.GetFullPath(args[2]))));
