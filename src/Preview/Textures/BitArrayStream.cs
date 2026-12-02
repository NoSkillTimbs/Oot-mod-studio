// ASTC decoder adapted from Ryujinx (https://github.com/Ryujinx/Ryujinx), MIT License,
// Copyright (c) 2018 Ryujinx Team and Contributors. Taken from Switch Toolbox's bundled copy.
// Changes: removed '#define DEBUG' (Debug.Assert would fail-fast on .NET), made types internal.
using System;
using System.Collections;

#nullable disable
namespace OotModStudio.Preview.Textures;

internal class BitArrayStream
{
	public BitArray BitsArray;

	public int Position { get; private set; }

	public BitArrayStream(BitArray BitArray)
	{
		BitsArray = BitArray;
		Position = 0;
	}

	public short ReadBits(int Length)
	{
		int num = 0;
		for (int i = Position; i < Position + Length; i++)
		{
			if (BitsArray[i])
			{
				num |= 1 << i - Position;
			}
		}
		Position += Length;
		return (short)num;
	}

	public int ReadBits(int Start, int End)
	{
		int num = 0;
		for (int i = Start; i <= End; i++)
		{
			if (BitsArray[i])
			{
				num |= 1 << i - Start;
			}
		}
		return num;
	}

	public int ReadBit(int Index)
	{
		return Convert.ToInt32(BitsArray[Index]);
	}

	public void WriteBits(int Value, int Length)
	{
		for (int i = Position; i < Position + Length; i++)
		{
			BitsArray[i] = ((Value >> i - Position) & 1) != 0;
		}
		Position += Length;
	}

	public byte[] ToByteArray()
	{
		byte[] array = new byte[(BitsArray.Length + 7) / 8];
		BitsArray.CopyTo(array, 0);
		return array;
	}

	public static int Replicate(int Value, int NumberBits, int ToBit)
	{
		if (NumberBits == 0)
		{
			return 0;
		}
		if (ToBit == 0)
		{
			return 0;
		}
		int num = Value & ((1 << NumberBits) - 1);
		int num2 = num;
		for (int i = NumberBits; i < ToBit; i += NumberBits)
		{
			int num3 = 0;
			if (NumberBits > ToBit - i)
			{
				int num4 = ToBit - i;
				num3 = NumberBits - num4;
				NumberBits = num4;
			}
			num2 <<= NumberBits;
			num2 |= num >> num3;
		}
		return num2;
	}

	public static int PopCnt(int Number)
	{
		int num = 0;
		while (Number != 0)
		{
			Number &= Number - 1;
			num++;
		}
		return num;
	}

	public static void BitTransferSigned(ref int a, ref int b)
	{
		b >>= 1;
		b |= a & 0x80;
		a >>= 1;
		a &= 63;
		if ((a & 0x20) != 0)
		{
			a -= 64;
		}
	}
}

