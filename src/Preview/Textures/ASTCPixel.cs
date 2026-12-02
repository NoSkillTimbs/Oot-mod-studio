// ASTC decoder adapted from Ryujinx (https://github.com/Ryujinx/Ryujinx), MIT License,
// Copyright (c) 2018 Ryujinx Team and Contributors. Taken from Switch Toolbox's bundled copy.
// Changes: removed '#define DEBUG' (Debug.Assert would fail-fast on .NET), made types internal.
using System;
using System.Diagnostics;

#nullable disable
namespace OotModStudio.Preview.Textures;

internal class ASTCPixel
{
	private byte[] BitDepth = new byte[4];

	public short R { get; set; }

	public short G { get; set; }

	public short B { get; set; }

	public short A { get; set; }

	public ASTCPixel(short _A, short _R, short _G, short _B)
	{
		A = _A;
		R = _R;
		G = _G;
		B = _B;
		for (int i = 0; i < 4; i++)
		{
			BitDepth[i] = 8;
		}
	}

	public void ClampByte()
	{
		R = Math.Min(Math.Max(R, (short)0), (short)255);
		G = Math.Min(Math.Max(G, (short)0), (short)255);
		B = Math.Min(Math.Max(B, (short)0), (short)255);
		A = Math.Min(Math.Max(A, (short)0), (short)255);
	}

	public short GetComponent(int Index)
	{
		return Index switch
		{
			0 => A, 
			1 => R, 
			2 => G, 
			3 => B, 
			_ => (short)0, 
		};
	}

	public void SetComponent(int Index, int Value)
	{
		switch (Index)
		{
		case 0:
			A = (short)Value;
			break;
		case 1:
			R = (short)Value;
			break;
		case 2:
			G = (short)Value;
			break;
		case 3:
			B = (short)Value;
			break;
		}
	}

	public void ChangeBitDepth(byte[] Depth)
	{
		for (int i = 0; i < 4; i++)
		{
			int value = ChangeBitDepth(GetComponent(i), BitDepth[i], Depth[i]);
			SetComponent(i, value);
			BitDepth[i] = Depth[i];
		}
	}

	private short ChangeBitDepth(short Value, byte OldDepth, byte NewDepth)
	{
		Debug.Assert(NewDepth <= 8);
		Debug.Assert(OldDepth <= 8);
		if (OldDepth == NewDepth)
		{
			return Value;
		}
		if (OldDepth == 0 && NewDepth != 0)
		{
			return (short)((1 << (int)NewDepth) - 1);
		}
		if (NewDepth > OldDepth)
		{
			return (short)BitArrayStream.Replicate(Value, OldDepth, NewDepth);
		}
		if (NewDepth == 0)
		{
			return 255;
		}
		byte b = (byte)(OldDepth - NewDepth);
		short num = Value;
		num = (short)(num + (1 << b - 1) >> (int)b);
		num = Math.Min(Math.Max((short)0, num), (short)((1 << (int)NewDepth) - 1));
		return (byte)num;
	}

	public int Pack()
	{
		ASTCPixel aSTCPixel = new ASTCPixel(A, R, G, B);
		byte[] depth = new byte[4] { 8, 8, 8, 8 };
		aSTCPixel.ChangeBitDepth(depth);
		return ((byte)aSTCPixel.A << 24) | ((byte)aSTCPixel.B << 16) | ((byte)aSTCPixel.G << 8) | (byte)aSTCPixel.R;
	}

	public static ASTCPixel BlueContract(int a, int r, int g, int b)
	{
		return new ASTCPixel((short)a, (short)(r + b >> 1), (short)(g + b >> 1), (short)b);
	}
}

