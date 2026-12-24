// The live tests spend most of their time waiting for the API, so run several at once.
[assembly: Parallelize(Workers = 4, Scope = ExecutionScope.MethodLevel)]
