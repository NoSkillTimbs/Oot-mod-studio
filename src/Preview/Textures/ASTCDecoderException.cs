// ASTC decoder adapted from Ryujinx (https://github.com/Ryujinx/Ryujinx), MIT License,
// Copyright (c) 2018 Ryujinx Team and Contributors. Taken from Switch Toolbox's bundled copy.
// Changes: removed '#define DEBUG' (Debug.Assert would fail-fast on .NET), made types internal.
using System;

#nullable disable
namespace OotModStudio.Preview.Textures;

internal class ASTCDecoderException : Exception
{
	public ASTCDecoderException(string ExMsg)
		: base(ExMsg)
	{
	}
}

