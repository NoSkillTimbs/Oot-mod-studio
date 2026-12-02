// ASTC decoder adapted from Ryujinx (https://github.com/Ryujinx/Ryujinx), MIT License,
// Copyright (c) 2018 Ryujinx Team and Contributors. Taken from Switch Toolbox's bundled copy.
// Changes: removed '#define DEBUG' (Debug.Assert would fail-fast on .NET), made types internal.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

#nullable disable
namespace OotModStudio.Preview.Textures;

internal static class ASTCDecoder
{
	private struct TexelWeightParams
	{
		public int Width;

		public int Height;

		public bool DualPlane;

		public int MaxWeight;

		public bool Error;

		public bool VoidExtentLDR;

		public bool VoidExtentHDR;

		public int GetPackedBitSize()
		{
			int num = Height * Width;
			if (DualPlane)
			{
				num *= 2;
			}
			return IntegerEncoded.CreateEncoding(MaxWeight).GetBitLength(num);
		}

		public int GetNumWeightValues()
		{
			int num = Width * Height;
			if (DualPlane)
			{
				num *= 2;
			}
			return num;
		}
	}

	public static bool DecompressBlock(byte[] InputBuffer, int[] OutputBuffer, int BlockWidth, int BlockHeight)
	{
		BitArrayStream bitArrayStream = new BitArrayStream(new BitArray(InputBuffer));
		TexelWeightParams texelParams = DecodeBlockInfo(bitArrayStream);
		if (texelParams.Error)
		{
			throw new Exception("Invalid block mode");
		}
		if (texelParams.VoidExtentLDR)
		{
			FillVoidExtentLDR(bitArrayStream, OutputBuffer, BlockWidth, BlockHeight);
			return true;
		}
		if (texelParams.VoidExtentHDR)
		{
			throw new Exception("HDR void extent blocks are unsupported!");
		}
		if (texelParams.Width > BlockWidth)
		{
			throw new Exception("Texel weight grid width should be smaller than block width");
		}
		if (texelParams.Height > BlockHeight)
		{
			throw new Exception("Texel weight grid height should be smaller than block height");
		}
		int num = bitArrayStream.ReadBits(2) + 1;
		Debug.Assert(num <= 4);
		if (num == 4 && texelParams.DualPlane)
		{
			throw new Exception("Dual plane mode is incompatible with four partition blocks");
		}
		int num2 = -1;
		uint[] array = new uint[4];
		BitArrayStream bitArrayStream2 = new BitArrayStream(new BitArray(128));
		uint num3 = 0u;
		int seed;
		if (num == 1)
		{
			array[0] = (uint)bitArrayStream.ReadBits(4);
			seed = 0;
		}
		else
		{
			seed = bitArrayStream.ReadBits(10);
			num3 = (uint)bitArrayStream.ReadBits(6);
		}
		uint num4 = num3 & 3;
		int packedBitSize = texelParams.GetPackedBitSize();
		int num5 = 128 - packedBitSize - bitArrayStream.Position;
		uint num6 = 0u;
		if (num4 != 0)
		{
			switch (num)
			{
			case 2:
				num6 += 2;
				break;
			case 3:
				num6 += 5;
				break;
			case 4:
				num6 += 8;
				break;
			default:
				Debug.Assert(condition: false);
				break;
			}
		}
		num5 -= (int)num6;
		int num7 = 0;
		if (texelParams.DualPlane)
		{
			num7 = 2;
		}
		num5 -= num7;
		int numberBitsForColorData = num5;
		while (num5 > 0)
		{
			int length = Math.Min(num5, 8);
			int value = bitArrayStream.ReadBits(length);
			bitArrayStream2.WriteBits(value, length);
			num5 -= 8;
		}
		num2 = bitArrayStream.ReadBits(num7);
		if (num4 != 0)
		{
			uint num8 = (uint)bitArrayStream.ReadBits((int)num6);
			uint num9 = (num8 << 6) | num3;
			num9 >>= 2;
			bool[] array2 = new bool[4];
			for (int i = 0; i < num; i++)
			{
				array2[i] = (num9 & 1) != 0;
				num9 >>= 1;
			}
			byte[] array3 = new byte[4];
			for (int j = 0; j < num; j++)
			{
				array3[j] = (byte)(num9 & 3);
				num9 >>= 2;
				Debug.Assert(array3[j] <= 3);
			}
			for (int k = 0; k < num; k++)
			{
				array[k] = num4;
				if (!array2[k])
				{
					array[k]--;
				}
				array[k] <<= 2;
				array[k] |= array3[k];
			}
		}
		else if (num > 1)
		{
			uint num10 = num3 >> 2;
			for (uint num11 = 0u; num11 < num; num11++)
			{
				array[num11] = num10;
			}
		}
		for (int l = 0; l < num; l++)
		{
			Debug.Assert(array[l] < 16);
		}
		Debug.Assert(bitArrayStream.Position + texelParams.GetPackedBitSize() == 128);
		int[] array4 = new int[32];
		DecodeColorValues(array4, bitArrayStream2.ToByteArray(), array, num, numberBitsForColorData);
		ASTCPixel[][] array5 = new ASTCPixel[4][]
		{
			new ASTCPixel[2],
			new ASTCPixel[2],
			new ASTCPixel[2],
			new ASTCPixel[2]
		};
		int ColorValuesPosition = 0;
		for (int m = 0; m < num; m++)
		{
			ComputeEndpoints(array5[m], array4, array[m], ref ColorValuesPosition);
		}
		byte[] array6 = (byte[])InputBuffer.Clone();
		for (int n = 0; n < 8; n++)
		{
			byte b = ReverseByte(array6[n]);
			byte b2 = ReverseByte(array6[15 - n]);
			array6[n] = b2;
			array6[15 - n] = b;
		}
		int num12 = (texelParams.GetPackedBitSize() >> 3) + 1;
		array6[num12 - 1] &= (byte)((1 << texelParams.GetPackedBitSize() % 8) - 1);
		int num13 = 16 - num12;
		for (int num14 = num12; num14 < num12 + num13; num14++)
		{
			array6[num14] = 0;
		}
		List<IntegerEncoded> list = new List<IntegerEncoded>();
		BitArrayStream bitStream = new BitArrayStream(new BitArray(array6));
		IntegerEncoded.DecodeIntegerSequence(list, bitStream, texelParams.MaxWeight, texelParams.GetNumWeightValues());
		int[][] array7 = new int[2][]
		{
			new int[144],
			new int[144]
		};
		UnquantizeTexelWeights(array7, list, texelParams, BlockWidth, BlockHeight);
		for (int num15 = 0; num15 < BlockHeight; num15++)
		{
			for (int num16 = 0; num16 < BlockWidth; num16++)
			{
				int num17 = Select2DPartition(seed, num16, num15, num, BlockHeight * BlockWidth < 32);
				Debug.Assert(num17 < num);
				ASTCPixel aSTCPixel = new ASTCPixel(0, 0, 0, 0);
				for (int num18 = 0; num18 < 4; num18++)
				{
					int component = array5[num17][0].GetComponent(num18);
					component = BitArrayStream.Replicate(component, 8, 16);
					int component2 = array5[num17][1].GetComponent(num18);
					component2 = BitArrayStream.Replicate(component2, 8, 16);
					int num19 = 0;
					if (texelParams.DualPlane && ((num2 + 1) & 3) == num18)
					{
						num19 = 1;
					}
					int num20 = array7[num19][num15 * BlockWidth + num16];
					int num21 = (component * (64 - num20) + component2 * num20 + 32) / 64;
					if (num21 == 65535)
					{
						aSTCPixel.SetComponent(num18, 255);
						continue;
					}
					double num22 = num21;
					aSTCPixel.SetComponent(num18, (int)(255.0 * (num22 / 65536.0) + 0.5));
				}
				OutputBuffer[num15 * BlockWidth + num16] = aSTCPixel.Pack();
			}
		}
		return true;
	}

	private static int Select2DPartition(int Seed, int X, int Y, int PartitionCount, bool IsSmallBlock)
	{
		return SelectPartition(Seed, X, Y, 0, PartitionCount, IsSmallBlock);
	}

	private static int SelectPartition(int Seed, int X, int Y, int Z, int PartitionCount, bool IsSmallBlock)
	{
		if (PartitionCount == 1)
		{
			return 0;
		}
		if (IsSmallBlock)
		{
			X <<= 1;
			Y <<= 1;
			Z <<= 1;
		}
		Seed += (PartitionCount - 1) * 1024;
		int num = Hash52((uint)Seed);
		byte b = (byte)(num & 0xF);
		byte b2 = (byte)((num >> 4) & 0xF);
		byte b3 = (byte)((num >> 8) & 0xF);
		byte b4 = (byte)((num >> 12) & 0xF);
		byte b5 = (byte)((num >> 16) & 0xF);
		byte b6 = (byte)((num >> 20) & 0xF);
		byte b7 = (byte)((num >> 24) & 0xF);
		byte b8 = (byte)((num >> 28) & 0xF);
		byte b9 = (byte)((num >> 18) & 0xF);
		byte b10 = (byte)((num >> 22) & 0xF);
		byte b11 = (byte)((num >> 26) & 0xF);
		byte b12 = (byte)(((num >> 30) | (num << 2)) & 0xF);
		b *= b;
		b2 *= b2;
		b3 *= b3;
		b4 *= b4;
		b5 *= b5;
		b6 *= b6;
		b7 *= b7;
		b8 *= b8;
		b9 *= b9;
		b10 *= b10;
		b11 *= b11;
		b12 *= b12;
		int num2;
		int num3;
		if ((Seed & 1) != 0)
		{
			num2 = (((Seed & 2) != 0) ? 4 : 5);
			num3 = ((PartitionCount == 3) ? 6 : 5);
		}
		else
		{
			num2 = ((PartitionCount == 3) ? 6 : 5);
			num3 = (((Seed & 2) != 0) ? 4 : 5);
		}
		int num4 = (((Seed & 0x10) != 0) ? num2 : num3);
		b = (byte)(b >> num2);
		b2 = (byte)(b2 >> num3);
		b3 = (byte)(b3 >> num2);
		b4 = (byte)(b4 >> num3);
		b5 = (byte)(b5 >> num2);
		b6 = (byte)(b6 >> num3);
		b7 = (byte)(b7 >> num2);
		b8 = (byte)(b8 >> num3);
		b9 = (byte)(b9 >> num4);
		b10 = (byte)(b10 >> num4);
		b11 = (byte)(b11 >> num4);
		b12 = (byte)(b12 >> num4);
		int num5 = b * X + b2 * Y + b11 * Z + (num >> 14);
		int num6 = b3 * X + b4 * Y + b12 * Z + (num >> 10);
		int num7 = b5 * X + b6 * Y + b9 * Z + (num >> 6);
		int num8 = b7 * X + b8 * Y + b10 * Z + (num >> 2);
		num5 &= 0x3F;
		num6 &= 0x3F;
		num7 &= 0x3F;
		num8 &= 0x3F;
		if (PartitionCount < 4)
		{
			num8 = 0;
		}
		if (PartitionCount < 3)
		{
			num7 = 0;
		}
		if (num5 >= num6 && num5 >= num7 && num5 >= num8)
		{
			return 0;
		}
		if (num6 >= num7 && num6 >= num8)
		{
			return 1;
		}
		if (num7 >= num8)
		{
			return 2;
		}
		return 3;
	}

	private static int Hash52(uint Val)
	{
		Val ^= Val >> 15;
		Val -= Val << 17;
		Val += Val << 7;
		Val += Val << 4;
		Val ^= Val >> 5;
		Val += Val << 16;
		Val ^= Val >> 7;
		Val ^= Val >> 3;
		Val ^= Val << 6;
		Val ^= Val >> 17;
		return (int)Val;
	}

	private static void UnquantizeTexelWeights(int[][] OutputBuffer, List<IntegerEncoded> Weights, TexelWeightParams TexelParams, int BlockWidth, int BlockHeight)
	{
		int num = 0;
		int[][] array = new int[2][]
		{
			new int[144],
			new int[144]
		};
		for (int i = 0; i < Weights.Count; i++)
		{
			array[0][num] = UnquantizeTexelWeight(Weights[i]);
			if (TexelParams.DualPlane)
			{
				i++;
				array[1][num] = UnquantizeTexelWeight(Weights[i]);
				if (i == Weights.Count)
				{
					break;
				}
			}
			if (++num >= TexelParams.Width * TexelParams.Height)
			{
				break;
			}
		}
		int num2 = (1024 + BlockWidth / 2) / (BlockWidth - 1);
		int num3 = (1024 + BlockHeight / 2) / (BlockHeight - 1);
		int num4 = ((!TexelParams.DualPlane) ? 1 : 2);
		for (int j = 0; j < num4; j++)
		{
			for (int k = 0; k < BlockHeight; k++)
			{
				for (int l = 0; l < BlockWidth; l++)
				{
					int num5 = num2 * l;
					int num6 = num3 * k;
					int num7 = num5 * (TexelParams.Width - 1) + 32 >> 6;
					int num8 = num6 * (TexelParams.Height - 1) + 32 >> 6;
					int num9 = num7 >> 4;
					int num10 = num7 & 0xF;
					int num11 = num8 >> 4;
					int num12 = num8 & 0xF;
					int num13 = num10 * num12 + 8 >> 4;
					int num14 = num12 - num13;
					int num15 = num10 - num13;
					int num16 = 16 - num10 - num12 + num13;
					int num17 = num9 + num11 * TexelParams.Width;
					int num18 = 0;
					int num19 = 0;
					int num20 = 0;
					int num21 = 0;
					if (num17 < TexelParams.Width * TexelParams.Height)
					{
						num18 = array[j][num17];
					}
					if (num17 + 1 < TexelParams.Width * TexelParams.Height)
					{
						num19 = array[j][num17 + 1];
					}
					if (num17 + TexelParams.Width < TexelParams.Width * TexelParams.Height)
					{
						num20 = array[j][num17 + TexelParams.Width];
					}
					if (num17 + TexelParams.Width + 1 < TexelParams.Width * TexelParams.Height)
					{
						num21 = array[j][num17 + TexelParams.Width + 1];
					}
					OutputBuffer[j][k * BlockWidth + l] = num18 * num16 + num19 * num15 + num20 * num14 + num21 * num13 + 8 >> 4;
				}
			}
		}
	}

	private static int UnquantizeTexelWeight(IntegerEncoded IntEncoded)
	{
		int bitValue = IntEncoded.BitValue;
		int numberBits = IntEncoded.NumberBits;
		int num = BitArrayStream.Replicate(bitValue & 1, 1, 7);
		int num2 = 0;
		int num3 = 0;
		int num4 = 0;
		int num5 = 0;
		switch (IntEncoded.GetEncoding())
		{
		case IntegerEncoded.EIntegerEncoding.JustBits:
			num5 = BitArrayStream.Replicate(bitValue, numberBits, 6);
			break;
		case IntegerEncoded.EIntegerEncoding.Trit:
			num4 = IntEncoded.TritValue;
			Debug.Assert(num4 < 3);
			switch (numberBits)
			{
			case 0:
			{
				int[] array2 = new int[3] { 0, 32, 63 };
				num5 = array2[num4];
				break;
			}
			case 1:
				num3 = 50;
				break;
			case 2:
			{
				num3 = 23;
				int num8 = (bitValue >> 1) & 1;
				num2 = (num8 << 6) | (num8 << 2) | num8;
				break;
			}
			case 3:
			{
				num3 = 11;
				int num7 = (bitValue >> 1) & 3;
				num2 = (num7 << 5) | num7;
				break;
			}
			default:
				throw new ASTCDecoderException("Invalid trit encoding for texel weight");
			}
			break;
		case IntegerEncoded.EIntegerEncoding.Quint:
			num4 = IntEncoded.QuintValue;
			Debug.Assert(num4 < 5);
			switch (numberBits)
			{
			case 0:
			{
				int[] array = new int[5] { 0, 16, 32, 47, 63 };
				num5 = array[num4];
				break;
			}
			case 1:
				num3 = 28;
				break;
			case 2:
			{
				num3 = 13;
				int num6 = (bitValue >> 1) & 1;
				num2 = (num6 << 6) | (num6 << 1);
				break;
			}
			default:
				throw new ASTCDecoderException("Invalid quint encoding for texel weight");
			}
			break;
		}
		if (IntEncoded.GetEncoding() != IntegerEncoded.EIntegerEncoding.JustBits && numberBits > 0)
		{
			num5 = num4 * num3 + num2;
			num5 ^= num;
			num5 = (num & 0x20) | (num5 >> 2);
		}
		Debug.Assert(num5 < 64);
		if (num5 > 32)
		{
			num5++;
		}
		return num5;
	}

	private static byte ReverseByte(byte b)
	{
		return (byte)((((long)b * 2149582850L) & 0x884422110L) * 4311810305L >> 32);
	}

	private static uint[] ReadUintColorValues(int Number, int[] ColorValues, ref int ColorValuesPosition)
	{
		uint[] array = new uint[Number];
		for (int i = 0; i < Number; i++)
		{
			array[i] = (uint)ColorValues[ColorValuesPosition++];
		}
		return array;
	}

	private static int[] ReadIntColorValues(int Number, int[] ColorValues, ref int ColorValuesPosition)
	{
		int[] array = new int[Number];
		for (int i = 0; i < Number; i++)
		{
			array[i] = ColorValues[ColorValuesPosition++];
		}
		return array;
	}

	private static void ComputeEndpoints(ASTCPixel[] EndPoints, int[] ColorValues, uint ColorEndpointMode, ref int ColorValuesPosition)
	{
		switch (ColorEndpointMode)
		{
		case 0u:
		{
			uint[] array7 = ReadUintColorValues(2, ColorValues, ref ColorValuesPosition);
			EndPoints[0] = new ASTCPixel(255, (short)array7[0], (short)array7[0], (short)array7[0]);
			EndPoints[1] = new ASTCPixel(255, (short)array7[1], (short)array7[1], (short)array7[1]);
			break;
		}
		case 1u:
		{
			uint[] array6 = ReadUintColorValues(2, ColorValues, ref ColorValuesPosition);
			int num = (int)((array6[0] >> 2) | (array6[1] & 0xC0));
			int num2 = (int)Math.Min(num + (array6[1] & 0x3F), 255L);
			EndPoints[0] = new ASTCPixel(255, (short)num, (short)num, (short)num);
			EndPoints[1] = new ASTCPixel(255, (short)num2, (short)num2, (short)num2);
			break;
		}
		case 4u:
		{
			uint[] array4 = ReadUintColorValues(4, ColorValues, ref ColorValuesPosition);
			EndPoints[0] = new ASTCPixel((short)array4[2], (short)array4[0], (short)array4[0], (short)array4[0]);
			EndPoints[1] = new ASTCPixel((short)array4[3], (short)array4[1], (short)array4[1], (short)array4[1]);
			break;
		}
		case 5u:
		{
			int[] array10 = ReadIntColorValues(4, ColorValues, ref ColorValuesPosition);
			BitArrayStream.BitTransferSigned(ref array10[1], ref array10[0]);
			BitArrayStream.BitTransferSigned(ref array10[3], ref array10[2]);
			EndPoints[0] = new ASTCPixel((short)array10[2], (short)array10[0], (short)array10[0], (short)array10[0]);
			EndPoints[1] = new ASTCPixel((short)(array10[2] + array10[3]), (short)(array10[0] + array10[1]), (short)(array10[0] + array10[1]), (short)(array10[0] + array10[1]));
			EndPoints[0].ClampByte();
			EndPoints[1].ClampByte();
			break;
		}
		case 6u:
		{
			uint[] array2 = ReadUintColorValues(4, ColorValues, ref ColorValuesPosition);
			EndPoints[0] = new ASTCPixel(255, (short)(array2[0] * array2[3] >> 8), (short)(array2[1] * array2[3] >> 8), (short)(array2[2] * array2[3] >> 8));
			EndPoints[1] = new ASTCPixel(255, (short)array2[0], (short)array2[1], (short)array2[2]);
			break;
		}
		case 8u:
		{
			uint[] array3 = ReadUintColorValues(6, ColorValues, ref ColorValuesPosition);
			if (array3[1] + array3[3] + array3[5] >= array3[0] + array3[2] + array3[4])
			{
				EndPoints[0] = new ASTCPixel(255, (short)array3[0], (short)array3[2], (short)array3[4]);
				EndPoints[1] = new ASTCPixel(255, (short)array3[1], (short)array3[3], (short)array3[5]);
			}
			else
			{
				EndPoints[0] = ASTCPixel.BlueContract(255, (short)array3[1], (short)array3[3], (short)array3[5]);
				EndPoints[1] = ASTCPixel.BlueContract(255, (short)array3[0], (short)array3[2], (short)array3[4]);
			}
			break;
		}
		case 9u:
		{
			int[] array9 = ReadIntColorValues(6, ColorValues, ref ColorValuesPosition);
			BitArrayStream.BitTransferSigned(ref array9[1], ref array9[0]);
			BitArrayStream.BitTransferSigned(ref array9[3], ref array9[2]);
			BitArrayStream.BitTransferSigned(ref array9[5], ref array9[4]);
			if (array9[1] + array9[3] + array9[5] >= 0)
			{
				EndPoints[0] = new ASTCPixel(255, (short)array9[0], (short)array9[2], (short)array9[4]);
				EndPoints[1] = new ASTCPixel(255, (short)(array9[0] + array9[1]), (short)(array9[2] + array9[3]), (short)(array9[4] + array9[5]));
			}
			else
			{
				EndPoints[0] = ASTCPixel.BlueContract(255, array9[0] + array9[1], array9[2] + array9[3], array9[4] + array9[5]);
				EndPoints[1] = ASTCPixel.BlueContract(255, array9[0], array9[2], array9[4]);
			}
			EndPoints[0].ClampByte();
			EndPoints[1].ClampByte();
			break;
		}
		case 10u:
		{
			uint[] array8 = ReadUintColorValues(6, ColorValues, ref ColorValuesPosition);
			EndPoints[0] = new ASTCPixel((short)array8[4], (short)(array8[0] * array8[3] >> 8), (short)(array8[1] * array8[3] >> 8), (short)(array8[2] * array8[3] >> 8));
			EndPoints[1] = new ASTCPixel((short)array8[5], (short)array8[0], (short)array8[1], (short)array8[2]);
			break;
		}
		case 12u:
		{
			uint[] array5 = ReadUintColorValues(8, ColorValues, ref ColorValuesPosition);
			if (array5[1] + array5[3] + array5[5] >= array5[0] + array5[2] + array5[4])
			{
				EndPoints[0] = new ASTCPixel((short)array5[6], (short)array5[0], (short)array5[2], (short)array5[4]);
				EndPoints[1] = new ASTCPixel((short)array5[7], (short)array5[1], (short)array5[3], (short)array5[5]);
			}
			else
			{
				EndPoints[0] = ASTCPixel.BlueContract((short)array5[7], (short)array5[1], (short)array5[3], (short)array5[5]);
				EndPoints[1] = ASTCPixel.BlueContract((short)array5[6], (short)array5[0], (short)array5[2], (short)array5[4]);
			}
			break;
		}
		case 13u:
		{
			int[] array = ReadIntColorValues(8, ColorValues, ref ColorValuesPosition);
			BitArrayStream.BitTransferSigned(ref array[1], ref array[0]);
			BitArrayStream.BitTransferSigned(ref array[3], ref array[2]);
			BitArrayStream.BitTransferSigned(ref array[5], ref array[4]);
			BitArrayStream.BitTransferSigned(ref array[7], ref array[6]);
			if (array[1] + array[3] + array[5] >= 0)
			{
				EndPoints[0] = new ASTCPixel((short)array[6], (short)array[0], (short)array[2], (short)array[4]);
				EndPoints[1] = new ASTCPixel((short)(array[7] + array[6]), (short)(array[0] + array[1]), (short)(array[2] + array[3]), (short)(array[4] + array[5]));
			}
			else
			{
				EndPoints[0] = ASTCPixel.BlueContract(array[6] + array[7], array[0] + array[1], array[2] + array[3], array[4] + array[5]);
				EndPoints[1] = ASTCPixel.BlueContract(array[6], array[0], array[2], array[4]);
			}
			EndPoints[0].ClampByte();
			EndPoints[1].ClampByte();
			break;
		}
		default:
			throw new ASTCDecoderException("Unsupported color endpoint mode (is it HDR?)");
		}
	}

	private static void DecodeColorValues(int[] OutputValues, byte[] InputData, uint[] Modes, int NumberPartitions, int NumberBitsForColorData)
	{
		int num = 0;
		for (int i = 0; i < NumberPartitions; i++)
		{
			num += (int)((Modes[i] >> 2) + 1 << 1);
		}
		int num2 = 256;
		while (--num2 > 0)
		{
			IntegerEncoded other = IntegerEncoded.CreateEncoding(num2);
			int bitLength = other.GetBitLength(num);
			if (bitLength <= NumberBitsForColorData)
			{
				while (--num2 > 0 && IntegerEncoded.CreateEncoding(num2).MatchesEncoding(other))
				{
				}
				num2++;
				break;
			}
		}
		List<IntegerEncoded> list = new List<IntegerEncoded>();
		BitArrayStream bitStream = new BitArrayStream(new BitArray(InputData));
		IntegerEncoded.DecodeIntegerSequence(list, bitStream, num2, num);
		int num3 = 0;
		foreach (IntegerEncoded item in list)
		{
			int numberBits = item.NumberBits;
			int bitValue = item.BitValue;
			Debug.Assert(numberBits >= 1);
			int num4 = 0;
			int num5 = 0;
			int num6 = 0;
			int num7 = 0;
			num4 = BitArrayStream.Replicate(bitValue & 1, 1, 9);
			switch (item.GetEncoding())
			{
			case IntegerEncoded.EIntegerEncoding.JustBits:
				OutputValues[num3++] = BitArrayStream.Replicate(bitValue, numberBits, 8);
				break;
			case IntegerEncoded.EIntegerEncoding.Trit:
				num7 = item.TritValue;
				switch (numberBits)
				{
				case 1:
					num6 = 204;
					break;
				case 2:
				{
					num6 = 93;
					int num16 = (bitValue >> 1) & 1;
					num5 = (num16 << 8) | (num16 << 4) | (num16 << 2) | (num16 << 1);
					break;
				}
				case 3:
				{
					num6 = 44;
					int num15 = (bitValue >> 1) & 3;
					num5 = (num15 << 7) | (num15 << 2) | num15;
					break;
				}
				case 4:
				{
					num6 = 22;
					int num14 = (bitValue >> 1) & 7;
					num5 = (num14 << 6) | num14;
					break;
				}
				case 5:
				{
					num6 = 11;
					int num13 = (bitValue >> 1) & 0xF;
					num5 = (num13 << 5) | (num13 >> 2);
					break;
				}
				case 6:
				{
					num6 = 5;
					int num12 = (bitValue >> 1) & 0x1F;
					num5 = (num12 << 4) | (num12 >> 4);
					break;
				}
				default:
					throw new ASTCDecoderException("Unsupported trit encoding for color values!");
				}
				break;
			case IntegerEncoded.EIntegerEncoding.Quint:
				num7 = item.QuintValue;
				switch (numberBits)
				{
				case 1:
					num6 = 113;
					break;
				case 2:
				{
					num6 = 54;
					int num11 = (bitValue >> 1) & 1;
					num5 = (num11 << 8) | (num11 << 3) | (num11 << 2);
					break;
				}
				case 3:
				{
					num6 = 26;
					int num10 = (bitValue >> 1) & 3;
					num5 = (num10 << 7) | (num10 << 1) | (num10 >> 1);
					break;
				}
				case 4:
				{
					num6 = 13;
					int num9 = (bitValue >> 1) & 7;
					num5 = (num9 << 6) | (num9 >> 1);
					break;
				}
				case 5:
				{
					num6 = 6;
					int num8 = (bitValue >> 1) & 0xF;
					num5 = (num8 << 5) | (num8 >> 3);
					break;
				}
				default:
					throw new ASTCDecoderException("Unsupported quint encoding for color values!");
				}
				break;
			}
			if (item.GetEncoding() != IntegerEncoded.EIntegerEncoding.JustBits)
			{
				int num17 = num7 * num6 + num5;
				num17 ^= num4;
				num17 = (num4 & 0x80) | (num17 >> 2);
				OutputValues[num3++] = num17;
			}
		}
		for (int j = 0; j < num; j++)
		{
			Debug.Assert(OutputValues[j] <= 255);
		}
	}

	private static void FillVoidExtentLDR(BitArrayStream BitStream, int[] OutputBuffer, int BlockWidth, int BlockHeight)
	{
		for (int i = 0; i < 4; i++)
		{
			BitStream.ReadBits(13);
		}
		ushort num = (ushort)BitStream.ReadBits(16);
		ushort num2 = (ushort)BitStream.ReadBits(16);
		ushort num3 = (ushort)BitStream.ReadBits(16);
		ushort num4 = (ushort)BitStream.ReadBits(16);
		int num5 = (num >> 8) | (num2 & 0xFF00) | ((num3 & 0xFF00) << 8) | ((num4 & 0xFF00) << 16);
		for (int j = 0; j < BlockHeight; j++)
		{
			for (int k = 0; k < BlockWidth; k++)
			{
				OutputBuffer[j * BlockWidth + k] = num5;
			}
		}
	}

	private static TexelWeightParams DecodeBlockInfo(BitArrayStream BitStream)
	{
		TexelWeightParams result = default;
		ushort num = (ushort)BitStream.ReadBits(11);
		if ((num & 0x1FF) == 508)
		{
			if ((num & 0x200) != 0)
			{
				result.VoidExtentHDR = true;
			}
			else
			{
				result.VoidExtentLDR = true;
			}
			if ((num & 0x400) == 0 || BitStream.ReadBits(1) == 0)
			{
				result.Error = true;
			}
			return result;
		}
		if ((num & 0xF) == 0)
		{
			result.Error = true;
			return result;
		}
		if ((num & 3) == 0 && (num & 0x1C0) == 448)
		{
			result.Error = true;
			return result;
		}
		int num2 = 0;
		if ((num & 1) != 0 || (num & 2) != 0)
		{
			if ((num & 8) != 0)
			{
				if ((num & 4) != 0)
				{
					num2 = (((num & 0x100) == 0) ? 3 : 4);
				}
				else
				{
					num2 = 2;
				}
			}
			else
			{
				num2 = (((num & 4) != 0) ? 1 : 0);
			}
		}
		else if ((num & 0x100) == 0)
		{
			num2 = (((num & 0x80) == 0) ? 5 : 6);
		}
		else if ((num & 0x80) != 0)
		{
			Debug.Assert((num & 0x40) == 0);
			num2 = (((num & 0x20) == 0) ? 7 : 8);
		}
		else
		{
			num2 = 9;
		}
		Debug.Assert(num2 < 10);
		int num3 = (num >> 4) & 1;
		num3 = ((num2 >= 5) ? (num3 | ((num & 0xC) >> 1)) : (num3 | ((num & 3) << 1)));
		Debug.Assert(2 <= num3 && num3 <= 7);
		switch (num2)
		{
		case 0:
		{
			int num16 = (num >> 5) & 3;
			int num17 = (num >> 7) & 3;
			result.Width = num17 + 4;
			result.Height = num16 + 2;
			break;
		}
		case 1:
		{
			int num14 = (num >> 5) & 3;
			int num15 = (num >> 7) & 3;
			result.Width = num15 + 8;
			result.Height = num14 + 2;
			break;
		}
		case 2:
		{
			int num12 = (num >> 5) & 3;
			int num13 = (num >> 7) & 3;
			result.Width = num12 + 2;
			result.Height = num13 + 8;
			break;
		}
		case 3:
		{
			int num10 = (num >> 5) & 3;
			int num11 = (num >> 7) & 1;
			result.Width = num10 + 2;
			result.Height = num11 + 6;
			break;
		}
		case 4:
		{
			int num8 = (num >> 5) & 3;
			int num9 = (num >> 7) & 1;
			result.Width = num9 + 2;
			result.Height = num8 + 2;
			break;
		}
		case 5:
		{
			int num7 = (num >> 5) & 3;
			result.Width = 12;
			result.Height = num7 + 2;
			break;
		}
		case 6:
		{
			int num6 = (num >> 5) & 3;
			result.Width = num6 + 2;
			result.Height = 12;
			break;
		}
		case 7:
			result.Width = 6;
			result.Height = 10;
			break;
		case 8:
			result.Width = 10;
			result.Height = 6;
			break;
		case 9:
		{
			int num4 = (num >> 5) & 3;
			int num5 = (num >> 9) & 3;
			result.Width = num4 + 6;
			result.Height = num5 + 6;
			break;
		}
		default:
			result.Error = true;
			break;
		}
		bool dualPlane = num2 != 9 && (num & 0x400) != 0;
		if (num2 != 9 && (num & 0x200) != 0)
		{
			int[] array = new int[6] { 9, 11, 15, 19, 23, 31 };
			result.MaxWeight = array[num3 - 2];
		}
		else
		{
			int[] array2 = new int[6] { 1, 2, 3, 4, 5, 7 };
			result.MaxWeight = array2[num3 - 2];
		}
		result.DualPlane = dualPlane;
		return result;
	}
}

