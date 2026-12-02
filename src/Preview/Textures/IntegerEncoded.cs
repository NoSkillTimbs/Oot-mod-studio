// ASTC decoder adapted from Ryujinx (https://github.com/Ryujinx/Ryujinx), MIT License,
// Copyright (c) 2018 Ryujinx Team and Contributors. Taken from Switch Toolbox's bundled copy.
// Changes: removed '#define DEBUG' (Debug.Assert would fail-fast on .NET), made types internal.
using System.Collections;
using System.Collections.Generic;

#nullable disable
namespace OotModStudio.Preview.Textures;

internal struct IntegerEncoded
{
	public enum EIntegerEncoding
	{
		JustBits,
		Quint,
		Trit
	}

	private EIntegerEncoding Encoding;

	public int NumberBits { get; private set; }

	public int BitValue { get; private set; }

	public int TritValue { get; private set; }

	public int QuintValue { get; private set; }

	public IntegerEncoded(EIntegerEncoding _Encoding, int NumBits)
	{
		Encoding = _Encoding;
		NumberBits = NumBits;
		BitValue = 0;
		TritValue = 0;
		QuintValue = 0;
	}

	public bool MatchesEncoding(IntegerEncoded Other)
	{
		return Encoding == Other.Encoding && NumberBits == Other.NumberBits;
	}

	public EIntegerEncoding GetEncoding()
	{
		return Encoding;
	}

	public int GetBitLength(int NumberVals)
	{
		int num = NumberBits * NumberVals;
		if (Encoding == EIntegerEncoding.Trit)
		{
			num += (NumberVals * 8 + 4) / 5;
		}
		else if (Encoding == EIntegerEncoding.Quint)
		{
			num += (NumberVals * 7 + 2) / 3;
		}
		return num;
	}

	public static IntegerEncoded CreateEncoding(int MaxVal)
	{
		while (MaxVal > 0)
		{
			int num = MaxVal + 1;
			if ((num & (num - 1)) == 0)
			{
				return new IntegerEncoded(EIntegerEncoding.JustBits, BitArrayStream.PopCnt(MaxVal));
			}
			if (num % 3 == 0 && ((num / 3) & (num / 3 - 1)) == 0)
			{
				return new IntegerEncoded(EIntegerEncoding.Trit, BitArrayStream.PopCnt(num / 3 - 1));
			}
			if (num % 5 == 0 && ((num / 5) & (num / 5 - 1)) == 0)
			{
				return new IntegerEncoded(EIntegerEncoding.Quint, BitArrayStream.PopCnt(num / 5 - 1));
			}
			MaxVal--;
		}
		return new IntegerEncoded(EIntegerEncoding.JustBits, 0);
	}

	public static void DecodeTritBlock(BitArrayStream BitStream, List<IntegerEncoded> ListIntegerEncoded, int NumberBitsPerValue)
	{
		int[] array = new int[5];
		int[] array2 = new int[5];
		array[0] = BitStream.ReadBits(NumberBitsPerValue);
		int num = BitStream.ReadBits(2);
		array[1] = BitStream.ReadBits(NumberBitsPerValue);
		num |= BitStream.ReadBits(2) << 2;
		array[2] = BitStream.ReadBits(NumberBitsPerValue);
		num |= BitStream.ReadBits(1) << 4;
		array[3] = BitStream.ReadBits(NumberBitsPerValue);
		num |= BitStream.ReadBits(2) << 5;
		array[4] = BitStream.ReadBits(NumberBitsPerValue);
		num |= BitStream.ReadBits(1) << 7;
		int num2 = 0;
		BitArrayStream bitArrayStream = new BitArrayStream(new BitArray(new int[1] { num }));
		if (bitArrayStream.ReadBits(2, 4) == 7)
		{
			num2 = (bitArrayStream.ReadBits(5, 7) << 2) | bitArrayStream.ReadBits(0, 1);
			array2[4] = (array2[3] = 2);
		}
		else
		{
			num2 = bitArrayStream.ReadBits(0, 4);
			if (bitArrayStream.ReadBits(5, 6) == 3)
			{
				array2[4] = 2;
				array2[3] = bitArrayStream.ReadBit(7);
			}
			else
			{
				array2[4] = bitArrayStream.ReadBit(7);
				array2[3] = bitArrayStream.ReadBits(5, 6);
			}
		}
		BitArrayStream bitArrayStream2 = new BitArrayStream(new BitArray(new int[1] { num2 }));
		if (bitArrayStream2.ReadBits(0, 1) == 3)
		{
			array2[2] = 2;
			array2[1] = bitArrayStream2.ReadBit(4);
			array2[0] = (bitArrayStream2.ReadBit(3) << 1) | (bitArrayStream2.ReadBit(2) & ~bitArrayStream2.ReadBit(3));
		}
		else if (bitArrayStream2.ReadBits(2, 3) == 3)
		{
			array2[2] = 2;
			array2[1] = 2;
			array2[0] = bitArrayStream2.ReadBits(0, 1);
		}
		else
		{
			array2[2] = bitArrayStream2.ReadBit(4);
			array2[1] = bitArrayStream2.ReadBits(2, 3);
			array2[0] = (bitArrayStream2.ReadBit(1) << 1) | (bitArrayStream2.ReadBit(0) & ~bitArrayStream2.ReadBit(1));
		}
		for (int i = 0; i < 5; i++)
		{
			IntegerEncoded integerEncoded = new IntegerEncoded(EIntegerEncoding.Trit, NumberBitsPerValue);
			integerEncoded.BitValue = array[i];
			integerEncoded.TritValue = array2[i];
			IntegerEncoded item = integerEncoded;
			ListIntegerEncoded.Add(item);
		}
	}

	public static void DecodeQuintBlock(BitArrayStream BitStream, List<IntegerEncoded> ListIntegerEncoded, int NumberBitsPerValue)
	{
		int[] array = new int[3];
		int[] array2 = new int[3];
		array[0] = BitStream.ReadBits(NumberBitsPerValue);
		int num = BitStream.ReadBits(3);
		array[1] = BitStream.ReadBits(NumberBitsPerValue);
		num |= BitStream.ReadBits(2) << 3;
		array[2] = BitStream.ReadBits(NumberBitsPerValue);
		num |= BitStream.ReadBits(2) << 5;
		BitArrayStream bitArrayStream = new BitArrayStream(new BitArray(new int[1] { num }));
		if (bitArrayStream.ReadBits(1, 2) == 3 && bitArrayStream.ReadBits(5, 6) == 0)
		{
			array2[0] = (array2[1] = 4);
			array2[2] = (bitArrayStream.ReadBit(0) << 2) | ((bitArrayStream.ReadBit(4) & ~bitArrayStream.ReadBit(0)) << 1) | (bitArrayStream.ReadBit(3) & ~bitArrayStream.ReadBit(0));
		}
		else
		{
			int num2 = 0;
			if (bitArrayStream.ReadBits(1, 2) == 3)
			{
				array2[2] = 4;
				num2 = (bitArrayStream.ReadBits(3, 4) << 3) | ((~bitArrayStream.ReadBits(5, 6) & 3) << 1) | bitArrayStream.ReadBit(0);
			}
			else
			{
				array2[2] = bitArrayStream.ReadBits(5, 6);
				num2 = bitArrayStream.ReadBits(0, 4);
			}
			BitArrayStream bitArrayStream2 = new BitArrayStream(new BitArray(new int[1] { num2 }));
			if (bitArrayStream2.ReadBits(0, 2) == 5)
			{
				array2[1] = 4;
				array2[0] = bitArrayStream2.ReadBits(3, 4);
			}
			else
			{
				array2[1] = bitArrayStream2.ReadBits(3, 4);
				array2[0] = bitArrayStream2.ReadBits(0, 2);
			}
		}
		for (int i = 0; i < 3; i++)
		{
			IntegerEncoded integerEncoded = new IntegerEncoded(EIntegerEncoding.Quint, NumberBitsPerValue);
			integerEncoded.BitValue = array[i];
			integerEncoded.QuintValue = array2[i];
			IntegerEncoded item = integerEncoded;
			ListIntegerEncoded.Add(item);
		}
	}

	public static void DecodeIntegerSequence(List<IntegerEncoded> DecodeIntegerSequence, BitArrayStream BitStream, int MaxRange, int NumberValues)
	{
		IntegerEncoded item = CreateEncoding(MaxRange);
		int num = 0;
		while (num < NumberValues)
		{
			switch (item.GetEncoding())
			{
			case EIntegerEncoding.Quint:
				DecodeQuintBlock(BitStream, DecodeIntegerSequence, item.NumberBits);
				num += 3;
				break;
			case EIntegerEncoding.Trit:
				DecodeTritBlock(BitStream, DecodeIntegerSequence, item.NumberBits);
				num += 5;
				break;
			case EIntegerEncoding.JustBits:
				item.BitValue = BitStream.ReadBits(item.NumberBits);
				DecodeIntegerSequence.Add(item);
				num++;
				break;
			}
		}
	}
}

